@echo off
setlocal EnableDelayedExpansion
chcp 65001 >nul
mode con: cols=80 lines=35

:: ============================================================
:: Codes couleur ANSI (Windows 10+)
:: ============================================================
for /f %%a in ('echo prompt $E ^| cmd') do set "ESC=%%a"
set "RESET=%ESC%[0m"
set "BOLD=%ESC%[1m"
set "DIM=%ESC%[2m"
set "RED=%ESC%[91m"
set "GREEN=%ESC%[92m"
set "YELLOW=%ESC%[93m"
set "BLUE=%ESC%[94m"
set "MAGENTA=%ESC%[95m"
set "CYAN=%ESC%[96m"
set "WHITE=%ESC%[97m"
set "GRAY=%ESC%[90m"
set "BG_BLUE=%ESC%[44m"

:: ============================================================
:: Configuration
:: ============================================================
set "GH_OWNER=Varonia-Systems"

title %GH_OWNER% - Git Initializer

cls
echo.
echo  %CYAN%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%║%RESET%       %BOLD%%WHITE%🚀  V A R O N I A   S Y S T E M S   ―   G I T   I N I T%RESET%       %CYAN%║%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%║%RESET%              %GRAY%Initialisation automatisée d'un dépôt Unity%RESET%             %CYAN%║%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%╚══════════════════════════════════════════════════════════════════════╝%RESET%
echo.

:: ============================================================
:: ÉTAPE 1/8 : Vérification des prérequis
:: ============================================================
call :stepHeader "1" "8" "Vérification des prérequis"

call :checkTool "git" "Git" "https://git-scm.com/"
if errorlevel 1 goto :end_error

call :checkTool "gh" "GitHub CLI" "winget install --id GitHub.cli"
if errorlevel 1 goto :end_error

call :info "Vérification de l'authentification GitHub..."
gh auth status >nul 2>&1
if errorlevel 1 (
    call :error "Tu n'es pas authentifié sur GitHub CLI."
    call :hint "Lance : gh auth login"
    goto :end_error
)
call :success "Authentification GitHub OK"

call :info "Vérification du compte authentifié..."
for /f "delims=" %%U in ('gh api user --jq .login 2^>nul') do set "currentUser=%%U"

if not "!currentUser!"=="%GH_OWNER%" (
    call :warn "Compte authentifié : !currentUser! (attendu : %GH_OWNER%)"
    call :hint "Tu peux changer de compte avec : gh auth switch"
    call :ask "Continuer avec le compte !currentUser! ?" continueAnyway
    if /i not "!continueAnyway!"=="O" goto :end_cancelled
    set "GH_OWNER=!currentUser!"
) else (
    call :success "Compte !currentUser! confirmé"
)

echo.

:: ============================================================
:: ÉTAPE 2/8 : Saisie et validation
:: ============================================================
call :stepHeader "2" "8" "Configuration du dépôt"

:: Récupère le nom du dossier courant comme valeur par défaut
for %%I in ("%CD%") do set "defaultRepoName=%%~nxI"

:: Remplace les espaces par des tirets
set "defaultRepoName=!defaultRepoName: =-!"

:askRepoName
echo.
echo  %BOLD%%WHITE%▸%RESET% Nom du dépôt Git
echo    %GRAY%(Entrée pour utiliser : !defaultRepoName!)%RESET%
echo.
set "repoName="
set /p "repoName=  %CYAN%❯%RESET% "

:: Si vide, on prend le nom du dossier (déjà nettoyé)
if "!repoName!"=="" set "repoName=!defaultRepoName!"

:: Remplace les espaces par des tirets dans le nom saisi aussi
set "repoName=!repoName: =-!"

echo !repoName!| findstr /r /c:"^[A-Za-z0-9._-][A-Za-z0-9._-]*$" >nul
if errorlevel 1 (
    call :warn "Nom invalide. Lettres, chiffres, tirets, underscores et points uniquement."
    goto askRepoName
)

call :info "Vérification de la disponibilité..."
gh repo view !GH_OWNER!/!repoName! >nul 2>&1
if not errorlevel 1 (
    call :warn "Le dépôt !GH_OWNER!/!repoName! existe déjà sur GitHub."
    call :ask "Lier ce dossier au dépôt existant ?" overwrite
    if /i not "!overwrite!"=="O" goto askRepoName
    set repoExists=1
) else (
    call :success "Nom disponible"
    set repoExists=0
)

if !repoExists!==0 (
    echo.
    echo  %BOLD%%WHITE%▸%RESET% Visibilité du dépôt
    echo    %GRAY%[1] Privé  ^(par défaut^)%RESET%
    echo    %GRAY%[2] Public%RESET%
    echo.
    set "visibility="
    set /p "visibility=  %CYAN%❯%RESET% "
    if "!visibility!"=="2" (
        set "repoFlag=--public"
        set "visibilityLabel=🌍 Public"
    ) else (
        set "repoFlag=--private"
        set "visibilityLabel=🔒 Privé"
    )
)

echo.
echo  %BLUE%┌─────────────────────────  Récapitulatif  ─────────────────────────┐%RESET%
echo  %BLUE%│%RESET%                                                                   %BLUE%│%RESET%
call :recapLine "📁 Dossier" "%CD%"
call :recapLine "📦 Dépôt  " "!GH_OWNER!/!repoName!"
if !repoExists!==0 call :recapLine "👁  Type   " "!visibilityLabel!"
if !repoExists!==1 call :recapLine "🔗 Mode   " "Liaison à un dépôt existant"
echo  %BLUE%│%RESET%                                                                   %BLUE%│%RESET%
echo  %BLUE%└───────────────────────────────────────────────────────────────────┘%RESET%
echo.

call :ask "Confirmer la création ?" confirm
if /i not "!confirm!"=="O" goto :end_cancelled
echo.

:: ============================================================
:: ÉTAPE 3/8 : Init Git
:: ============================================================
call :stepHeader "3" "8" "Initialisation Git locale"

if exist ".git" (
    call :info "Git déjà initialisé dans ce dossier"
    git remote get-url origin >nul 2>&1
    if not errorlevel 1 (
        for /f "delims=" %%U in ('git remote get-url origin') do set "existingRemote=%%U"
        call :warn "Remote 'origin' déjà configuré : !existingRemote!"
        call :ask "Le supprimer et continuer ?" removeRemote
        if /i "!removeRemote!"=="O" (
            git remote remove origin
            call :success "Remote supprimé"
        ) else (
            goto :end_cancelled
        )
    )
) else (
    git init >nul 2>&1
    if errorlevel 1 (
        call :error "Échec de git init"
        goto :end_error
    )
    call :success "Git initialisé"
)
echo.

:: ============================================================
:: ÉTAPE 4/8 : .gitignore
:: ============================================================
call :stepHeader "4" "8" "Génération du .gitignore"

if exist ".gitignore" (
    call :ask ".gitignore existe déjà. Écraser ?" overwriteIgnore
    if /i not "!overwriteIgnore!"=="O" (
        call :info ".gitignore conservé"
        goto skipGitignore
    )
)

(
echo # ─── Unity ───
echo [Ll]ibrary/
echo [Tt]emp/
echo [Oo]bj/
echo [Bb]uild/
echo [Bb]uilds/
echo [Ll]ogs/
echo [Uu]serSettings/
echo [Mm]emoryCaptures/
echo [Rr]ecordings/
echo.
echo # ─── IDEs ───
echo .vs/
echo .idea/
echo .vscode/
echo *.csproj
echo *.unityproj
echo *.sln
echo *.suo
echo *.user
echo *.userprefs
echo *.pidb
echo *.booproj
echo *.svd
echo *.pdb
echo *.mdb
echo *.opendb
echo *.VC.db
echo.
echo # ─── OS ───
echo .DS_Store
echo Thumbs.db
echo *.tmp
echo.
echo # ─── Builds ───
echo *.apk
echo *.aab
echo *.unitypackage
echo *.app
echo crashlytics-build.properties
echo.
echo # ─── Scripts perso ───
echo push.bat
echo Init.bat
echo init-unity-git.bat
) > .gitignore

if not exist ".gitignore" (
    call :error "Échec de création du .gitignore"
    goto :end_error
)
call :success ".gitignore généré (Unity + IDEs + OS + Builds)"

:skipGitignore
echo.

:: ============================================================
:: ÉTAPE 5/8 : Branche main
:: ============================================================
call :stepHeader "5" "8" "Configuration de la branche main"
git branch -M main 2>nul
call :success "Branche main configurée"
echo.

:: ============================================================
:: ÉTAPE 6/8 : Stage
:: ============================================================
call :stepHeader "6" "8" "Ajout des fichiers"
call :info "Stage en cours..."
git add . >nul 2>&1
if errorlevel 1 (
    call :error "Échec de git add"
    goto :end_error
)

git diff --cached --quiet
if not errorlevel 1 (
    call :warn "Aucun fichier à committer"
    goto :end_error
)

for /f %%C in ('git diff --cached --numstat ^| find /c /v ""') do set "fileCount=%%C"
call :success "!fileCount! fichier(s) stagé(s)"
echo.

:: ============================================================
:: ÉTAPE 7/8 : Commit
:: ============================================================
call :stepHeader "7" "8" "Commit initial"
git commit -m "Initial commit" >nul 2>&1
if errorlevel 1 (
    call :error "Échec du commit"
    call :hint "Vérifie ta config Git : git config --global user.name / user.email"
    goto :end_error
)
call :success "Commit initial créé"
echo.

:: ============================================================
:: ÉTAPE 8/8 : Push
:: ============================================================
call :stepHeader "8" "8" "Création du dépôt distant et push"

if !repoExists!==1 (
    call :info "Liaison au dépôt existant..."
    git remote add origin https://github.com/!GH_OWNER!/!repoName!.git
    call :info "Push en cours..."
    git push -u origin main
    if errorlevel 1 (
        call :error "Échec du push"
        call :hint "Le repo distant contient peut-être déjà des commits."
        call :hint "Essaie : git pull origin main --allow-unrelated-histories"
        goto :end_error
    )
) else (
    call :info "Création du dépôt sur GitHub..."
    gh repo create !repoName! !repoFlag! --source=. --remote=origin --push
    if errorlevel 1 (
        call :error "Échec de la création du dépôt distant"
        goto :end_error
    )
)
call :success "Dépôt poussé sur GitHub"

echo.
echo  %GREEN%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %GREEN%║%RESET%                                                                      %GREEN%║%RESET%
echo  %GREEN%║%RESET%                  %BOLD%%WHITE%✨  D É P Ô T   P R Ê T   ✨%RESET%                        %GREEN%║%RESET%
echo  %GREEN%║%RESET%                                                                      %GREEN%║%RESET%
echo  %GREEN%╚══════════════════════════════════════════════════════════════════════╝%RESET%
echo.
echo    %BOLD%🔗 URL :%RESET% %CYAN%https://github.com/!GH_OWNER!/!repoName!%RESET%
echo.

call :ask "Ouvrir dans le navigateur ?" openBrowser
if /i "!openBrowser!"=="O" gh repo view !GH_OWNER!/!repoName! --web

echo.
echo  %GRAY%Appuie sur une touche pour quitter...%RESET%
pause >nul
endlocal
exit /b 0


:: ============================================================
:: FONCTIONS UTILITAIRES
:: ============================================================

:stepHeader
echo  %BG_BLUE%%WHITE%%BOLD% ÉTAPE %~1/%~2 %RESET% %BOLD%%~3%RESET%
echo  %DIM%────────────────────────────────────────────────────────────────────%RESET%
exit /b 0

:success
echo    %GREEN%✓%RESET% %~1
exit /b 0

:error
echo    %RED%✗%RESET% %BOLD%%RED%%~1%RESET%
exit /b 0

:warn
echo    %YELLOW%⚠%RESET%  %~1
exit /b 0

:info
echo    %BLUE%ℹ%RESET%  %GRAY%%~1%RESET%
exit /b 0

:hint
echo      %MAGENTA%↳%RESET% %DIM%%~1%RESET%
exit /b 0

:ask
echo.
set "%~2="
set /p "%~2=  %YELLOW%?%RESET% %~1 %GRAY%(O/N)%RESET% %CYAN%❯%RESET% "
exit /b 0

:checkTool
where %~1 >nul 2>&1
if errorlevel 1 (
    call :error "%~2 n'est pas installé ou pas dans le PATH"
    call :hint "Installation : %~3"
    exit /b 1
)
call :success "%~2 détecté"
exit /b 0

:recapLine
echo  %BLUE%│%RESET%   %BOLD%%~1%RESET%  %~2
exit /b 0

:end_error
echo.
echo  %RED%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %RED%║%RESET%                  %BOLD%%WHITE%❌  ÉCHEC DE L'OPÉRATION%RESET%                          %RED%║%RESET%
echo  %RED%╚══════════════════════════════════════════════════════════════════════╝%RESET%
echo.
pause
endlocal
exit /b 1

:end_cancelled
echo.
echo  %YELLOW%⚠  Opération annulée par l'utilisateur%RESET%
echo.
pause
endlocal
exit /b 0