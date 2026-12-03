using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using M2MqttUnity;
using Newtonsoft.Json;
using UnityEngine;
using uPLibrary.Networking.M2Mqtt.Messages;

namespace VaroniaBackOffice
{
    public class MQTTVaronia : M2MqttUnityClient
    {

        public ESoftState SoftState { get; private set; }
        
        
        protected void Start()
        {
            BackOfficeVaronia.OnConfigLoaded += HandleConfigLoaded;

            // If config is already loaded (singleton pattern safety), trigger it manually
            if (BackOfficeVaronia.Instance != null && BackOfficeVaronia.Instance.config != null)
            {
                HandleConfigLoaded();
            }
        }

        // OnConfigLoaded est un event STATIQUE : sans désabonnement, un MQTTVaronia détruit
        // (doublon, rechargement) resterait référencé et lèverait une MissingReferenceException.
        private void OnDestroy()
        {
            BackOfficeVaronia.OnConfigLoaded -= HandleConfigLoaded;
        }
        
        
        private void HandleConfigLoaded()
        {
            var cfg = BackOfficeVaronia.Instance.config;

            // Pas de broker configuré (poste sans back office) : inutile de tenter quoi que ce soit,
            // sinon une adresse vide part en résolution DNS et finit sur la machine locale.
            if (cfg == null || string.IsNullOrEmpty(cfg.MQTT_ServerIP))
            {
                VaroniaLog.Log("#[MQTT] Aucun serveur MQTT configuré — connexion ignorée.");
                return;
            }

            VaroniaLog.Log("#[MQTT] Config received via Event. Initializing connection...");
            this.brokerAddress = cfg.MQTT_ServerIP;

            // Connexion lancée en tâche de fond (voir M2MqttUnityClient) : le démarrage du jeu
            // n'attend jamais le broker.
            Connect();
        }
        
        
        
        protected override void OnConnected()
        {
            base.OnConnected();
            VaroniaLog.Log("#<color=Green>[Back Office Varonia] Successfully connected to the broker</color>");
            SoftState = ESoftState.GAME_LAUNCHED;

            // OnConnected est rappelé à CHAQUE reconnexion : sans arrêt de la précédente, les
            // coroutines de ping s'accumulaient (N reconnexions = N pings/seconde).
            if (_upConnectionRoutine != null) StopCoroutine(_upConnectionRoutine);
            _upConnectionRoutine = StartCoroutine(UpConnection());
            
            
            Subscribe();

            // Rejoue les messages émis avant l'établissement de la connexion. Flush BORNÉ : si la
            // connexion retombe pendant la purge, PublishMsg remet le message en file — reboucler
            // sur _pendingMsgs tant qu'elle n'est pas vide tournerait alors indéfiniment (freeze).
            int toFlush = _pendingMsgs.Count;
            for (int i = 0; i < toFlush && _pendingMsgs.Count > 0; i++)
                PublishMsg(_pendingMsgs.Dequeue());
        }



        public void Subscribe()
        {
            if (client == null || !client.IsConnected)
                return;

            try
            {
                client.Subscribe(new string[] { "ServerToUnity/" + BackOfficeVaronia.Instance.config.MQTT_IDClient }, new byte[] { MqttMsgBase.QOS_LEVEL_EXACTLY_ONCE });
            }
            catch (Exception e)
            {
                // Connexion perdue entre-temps : la reconnexion repassera par OnConnected.
                Debug.LogWarning("[Back Office Varonia] Abonnement MQTT impossible : " + e.Message);
            }
        }
        
        // Messages émis avant que la connexion (asynchrone) soit établie : mis en attente
        // puis flushés dans OnConnected. Évite l'erreur au boot (SetSoftState dès le Start)
        // et ne perd pas les premiers états.
        readonly Queue<string> _pendingMsgs = new Queue<string>();
        const int MaxPendingMsgs = 30;

        public void PublishMsg(string Msg)
        {
            // Poste sans back office (pas de broker configuré) : on ignore silencieusement.
            var cfg = BackOfficeVaronia.Instance != null ? BackOfficeVaronia.Instance.config : null;
            if (cfg == null || string.IsNullOrEmpty(cfg.MQTT_ServerIP))
                return;

            // Connexion pas encore établie : en attente (la connexion MQTT est asynchrone).
            if (client == null || !client.IsConnected)
            {
                if (_pendingMsgs.Count < MaxPendingMsgs) _pendingMsgs.Enqueue(Msg);
                return;
            }

            try
            {
                client.Publish("UnityToServer/" + cfg.MQTT_IDClient, System.Text.Encoding.UTF8.GetBytes(Msg), MqttMsgBase.QOS_LEVEL_EXACTLY_ONCE, false);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[Back Office Varonia] Error while publishing message: " + e.Message);
            }
        }
        
        
        

        protected override void DecodeMessage(string topic, byte[] message) // Receive Message
        {
            // IMPORTANT : la désérialisation DOIT rester dans le try. Un JSON malformé qui remonte
            // ici ferait échouer ProcessMqttMessageBackgroundQueue, la file ne serait jamais vidée
            // et le message fautif serait rejoué indéfiniment (réception MQTT bloquée).
            try
            {
                var payload = JsonConvert.DeserializeObject<MQTT_Payload>(System.Text.Encoding.UTF8.GetString(message));

                if (payload == null)
                {
                    Debug.LogWarning("[MQTT] Payload vide ou non désérialisable — message ignoré.");
                    return;
                }

                if (payload.sMethod == "GET_SOFTPARTYSTART_RESULT")
                    BackOfficeVaronia.Instance.TriggerStartGame(false);

                if (payload.sMethod == "GET_SOFTPARTYSKIPTUTOANDSTART_RESULT")
                    BackOfficeVaronia.Instance.TriggerStartGame(true);
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[MQTT] Failed to handle payload: {e.Message}");
            }
        }
        
        
        
        protected override void OnConnectionFailed(string errorMessage)
        {
            // LogWarning et pas LogError : un broker absent est un cas de fonctionnement normal
            // (poste hors back office, serveur pas encore démarré) et le jeu continue sans lui.
            Debug.LogWarning($"[Back Office Varonia] MQTT Fail to connect : {errorMessage}");
            ScheduleReconnect();
        }

        protected override void OnConnectionLost()
        {
            base.OnConnectionLost();
            ScheduleReconnect();
        }


        // Reconnexion : le démarrage ne doit jamais attendre le broker. Si la connexion échoue ou
        // tombe, on retente en tâche de fond toutes les ReconnectDelay secondes — le jeu tourne
        // normalement en attendant, et les messages émis entre-temps sont mis en file (PublishMsg).
        const float ReconnectDelay = 5f;
        private Coroutine _reconnectRoutine;

        private void ScheduleReconnect()
        {
            // une seule relance programmée à la fois
            if (_reconnectRoutine != null) return;
            // rien à retenter sans broker configuré
            var cfg = BackOfficeVaronia.Instance != null ? BackOfficeVaronia.Instance.config : null;
            if (cfg == null || string.IsNullOrEmpty(cfg.MQTT_ServerIP)) return;
            if (!gameObject.activeInHierarchy) return;

            _reconnectRoutine = StartCoroutine(ReconnectLoop());
        }

        IEnumerator ReconnectLoop()
        {
            while (client == null || !client.IsConnected)
            {
                // WaitForSecondsRealtime : indépendant de Time.timeScale (pauses, chargements)
                yield return new WaitForSecondsRealtime(ReconnectDelay);

                if (client != null && client.IsConnected) break;

                if (!IsConnecting) Connect();

                // on laisse la tentative se terminer avant d'en reprogrammer une
                while (IsConnecting) yield return null;
            }

            _reconnectRoutine = null;
        }
        
     
        public void SetSoftState(ESoftState eSoft)
        {
            PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTSTATE", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient, Items = { { "SoftState", eSoft } } }));
//            VaroniaLog.Log($"[MQTT] Published SoftState: {eSoft}");
            // Transition vers GAME_INPARTY = début de mission. On teste la transition (et pas l'état)
            // car le ping (UpConnection) re-publie le même état chaque seconde → pas de ré-armement.
            if (eSoft == ESoftState.GAME_INPARTY && SoftState != ESoftState.GAME_INPARTY)
                SoftPartyStarted = true;
            SoftState = eSoft;
        }
        
        
        
        
        
        
        
        // Ping Serveur — une seule instance active à la fois (voir OnConnected).
        private Coroutine _upConnectionRoutine;

        IEnumerator UpConnection()
        {
            while (true)
            {
                yield return new WaitForSeconds(1);
                SetSoftState(SoftState);
            }
        }

        
        
        
        
        
        /// <summary>True = mission en cours. Passe à true à la transition vers GAME_INPARTY (= début
        /// de partie, signalé par les scénarios) ou via SetSoftPartyStarted(), et à false via
        /// SetSoftPartyClosed(). Posé même sans MQTT. Lu par la GodView pour le chrono de mission.</summary>
        public bool SoftPartyStarted { get; private set; }

        public void SetSoftPartyStarted()
        {
            SoftPartyStarted = true;
            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTPARTYSTARTED", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient }));
            }
        }

     
        public void SetSoftPartyClosed()
        {
            SoftPartyStarted = false;
            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTPARTYCLOSED", CallerDeviceID =BackOfficeVaronia.Instance.config.MQTT_IDClient }));
            }
        }
        
        public void SetSoftPiloteDevice(string Key, bool State)
        {
            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTPILOTDEVICE", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient, Items = { { "Key", Key }, { "State", State } } }));
                SETDB_ADDEVENT("SET_SOFTPILOTDEVICE");
            }
        }
        
        public void SETDB_ADDEVENT(string Type)
        {
            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SETDB_ADDEVENT", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient, Items = { { "Type", Application.productName + "_" + Type } } }));
            }

        }

        /// <summary>
        /// Envoie la note (1..5 étoiles) donnée par le joueur au back-office. Même logique que les autres
        /// SET_ : payload MQTT_Payload publié sur UnityToServer/&lt;IDClient&gt;, uniquement si un serveur
        /// MQTT est configuré. Le back-office reçoit sMethod="SET_SOFTRATING" avec Rating + GameValue.
        /// En plus, on trace l'événement via SETDB_ADDEVENT (canal déjà supporté) pour ne rien perdre.
        /// </summary>
        public void SetRating(int rating)
        {
            if (String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
                return;

            var D = new Dictionary<string, object>
            {
                { "Rating",    rating },
                { "GameValue", ReadGameId() },
            };
            PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload
            {
                sMethod        = "SET_SOFTRATING",
                CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient,
                Items          = D
            }));

            // Trace aussi comme événement DB (déjà géré côté serveur) : "<Produit>_Rating_<n>".
            SETDB_ADDEVENT("Rating_" + rating);
        }

        /// <summary>GameID lu depuis StreamingAssets/GameID.txt (9999 par défaut si absent/illisible).
        /// Source unique pour SetRating et SetScore.</summary>
        private static int ReadGameId()
        {
            try
            {
                using (var sr = new StreamReader(Application.streamingAssetsPath + "/GameID.txt"))
                    return int.Parse(sr.ReadToEnd());
            }
            // Fichier absent = cas NORMAL (jeu non référencé côté back-office) → défaut silencieux.
            catch { return 9999; }
        }

        
        
#if GAME_SCORE
        public void SetScore(GameScore Score)
        {

            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                int GameId = ReadGameId();

                var D = new Dictionary<string, object>();
                D.Add("Data", Score);
                D.Add("GameValue", GameId);
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTSCORE", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient, Items = D }));
            }

        }

        public void SetLiveScore(GameScore Score)
        {

            if (!String.IsNullOrEmpty(BackOfficeVaronia.Instance.config.MQTT_ServerIP))
            {
                int GameId = ReadGameId();

                var D = new Dictionary<string, object>();
                D.Add("Data", Score);
                D.Add("GameValue", GameId);
                PublishMsg(JsonConvert.SerializeObject(new MQTT_Payload() { sMethod = "SET_SOFTSCORELIVE", CallerDeviceID = BackOfficeVaronia.Instance.config.MQTT_IDClient, Items = D }));
            }

        }
#endif

        
        
        
        
    }


    public class MQTT_Payload
    {
        public int CallerDeviceID { get; set; }
        public int TargetDeviceID { get; set; }
      
        public string sMethod { get; set; }
        public Dictionary<string, object> Items { get; set; }

        public MQTT_Payload()
        {
            Items = new Dictionary<string, object>();
        }
    }
    
    }
    

