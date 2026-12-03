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
set "BG_GREEN=%ESC%[42m"

title Varonia Systems - Git Push

cls
echo.
echo  %CYAN%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%║%RESET%        %BOLD%%WHITE%🚀  V A R O N I A   ―   P U S H   T O   G I T H U B%RESET%          %CYAN%║%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%║%RESET%               %GRAY%Versioning automatique + commit + push%RESET%                 %CYAN%║%RESET%
echo  %CYAN%║%RESET%                                                                      %CYAN%║%RESET%
echo  %CYAN%╚══════════════════════════════════════════════════════════════════════╝%RESET%
echo.

:: ============================================================
:: ÉTAPE 1/6 : Vérifications préalables
:: ============================================================
call :stepHeader "1" "6" "Vérifications préalables"

:: Git installé ?
where git >nul 2>&1
if errorlevel 1 (
    call :error "Git n'est pas installé"
    goto :end_error
)
call :success "Git détecté"

:: Dans un repo Git ?
git rev-parse --is-inside-work-tree >nul 2>&1
if errorlevel 1 (
    call :error "Ce dossier n'est pas un dépôt Git"
    call :hint "Lance d'abord init-unity-git.bat"
    goto :end_error
)
call :success "Dépôt Git détecté"

:: Remote configuré ?
git remote get-url origin >nul 2>&1
if errorlevel 1 (
    call :error "Aucun remote 'origin' configuré"
    call :hint "Configure-le avec : git remote add origin <url>"
    goto :end_error
)
for /f "delims=" %%U in ('git remote get-url origin') do set "remoteUrl=%%U"
call :success "Remote : !remoteUrl!"

:: Branche actuelle
for /f "delims=" %%B in ('git rev-parse --abbrev-ref HEAD') do set "currentBranch=%%B"
call :info "Branche courante : %BOLD%!currentBranch!%RESET%"

echo.

:: ============================================================
:: ÉTAPE 2/6 : Détection des changements
:: ============================================================
call :stepHeader "2" "6" "Détection des changements"

:: Vérifier qu'il y a des modifications
git diff --quiet
set "hasUnstaged=!errorlevel!"
git diff --cached --quiet
set "hasStaged=!errorlevel!"

git status --porcelain > "%TEMP%\gitstatus.txt"
for /f %%C in ('type "%TEMP%\gitstatus.txt" ^| find /c /v ""') do set "changeCount=%%C"
del "%TEMP%\gitstatus.txt" >nul 2>&1

if "!changeCount!"=="0" (
    call :warn "Aucun changement à committer"
    call :ask "Pousser quand même les commits locaux non envoyés ?" pushAnyway
    if /i not "!pushAnyway!"=="O" goto :end_cancelled
    set "skipCommit=1"
) else (
    call :success "!changeCount! fichier(s) modifié(s)"
    set "skipCommit=0"
    
    :: Aperçu des changements
    echo.
    echo  %DIM%─────────────────────  Fichiers modifiés  ─────────────────────%RESET%
    git status --short
    echo  %DIM%───────────────────────────────────────────────────────────────%RESET%
)

echo.

:: ============================================================
:: ÉTAPE 3/6 : Versioning (si package.json présent)
:: ============================================================
call :stepHeader "3" "6" "Gestion de la version"

if not exist "package.json" (
    call :info "Pas de package.json détecté, étape ignorée"
    set "newVersion="
    goto skipVersion
)

:: Lire la version actuelle
for /f "tokens=2 delims=:," %%A in ('findstr /i "version" package.json') do (
    set "currentVersion=%%~A"
    set "currentVersion=!currentVersion: =!"
    set "currentVersion=!currentVersion:"=!"
)

call :info "Version actuelle : %BOLD%!currentVersion!%RESET%"

:: Choix du type d'incrément
echo.
echo  %BOLD%%WHITE%▸%RESET% Type d'incrément
echo    %GRAY%[1] Patch  ^(bug fix^)        x.y.Z+1   ^(défaut^)%RESET%
echo    %GRAY%[2] Minor  ^(feature^)        x.Y+1.0%RESET%
echo    %GRAY%[3] Major  ^(breaking^)       X+1.0.0%RESET%
echo    %GRAY%[4] Skip   ^(pas d'incrément^)%RESET%
echo.
set "bumpType="
set /p "bumpType=  %CYAN%❯%RESET% "

:: Séparer la version en X.Y.Z
for /f "tokens=1,2,3 delims=." %%A in ("!currentVersion!") do (
    set major=%%A
    set minor=%%B
    set patch=%%C
)

if "!bumpType!"=="2" (
    set /a minor=minor+1
    set patch=0
    set "bumpLabel=minor"
) else if "!bumpType!"=="3" (
    set /a major=major+1
    set minor=0
    set patch=0
    set "bumpLabel=major"
) else if "!bumpType!"=="4" (
    set "newVersion=!currentVersion!"
    set "bumpLabel=skip"
    call :info "Version conservée : !currentVersion!"
    goto skipBump
) else (
    set /a patch=patch+1
    set "bumpLabel=patch"
)

set "newVersion=!major!.!minor!.!patch!"
call :success "!bumpLabel! : !currentVersion! → %BOLD%!newVersion!%RESET%"

:: Mise à jour du package.json via PowerShell
powershell -NoProfile -Command "(Get-Content package.json -Raw) -replace '\"version\":\s*\"[0-9]+\.[0-9]+\.[0-9]+\"', '\"version\": \"!newVersion!\"' | Set-Content package.json -NoNewline"
if errorlevel 1 (
    call :error "Échec de la mise à jour de package.json"
    goto :end_error
)
call :success "package.json mis à jour"

:skipBump
:skipVersion
echo.

:: ============================================================
:: ÉTAPE 4/6 : Message de commit
:: ============================================================
call :stepHeader "4" "6" "Message de commit"

if "!skipCommit!"=="1" goto skipCommit

:askCommit
echo.
echo  %BOLD%%WHITE%▸%RESET% Message de commit
echo    %GRAY%(décris brièvement les changements)%RESET%
echo.
set "commitMessage="
set /p "commitMessage=  %CYAN%❯%RESET% "

if "!commitMessage!"=="" (
    call :warn "Le message ne peut pas être vide"
    goto askCommit
)

:: Construire le message final
if defined newVersion (
    if not "!bumpLabel!"=="skip" (
        set "fullCommitMessage=!commitMessage! ^(v!newVersion!^)"
    ) else (
        set "fullCommitMessage=!commitMessage!"
    )
) else (
    set "fullCommitMessage=!commitMessage!"
)

call :info "Message final : %BOLD%!fullCommitMessage!%RESET%"

:skipCommit
echo.

:: ============================================================
:: ÉTAPE 5/6 : Récapitulatif
:: ============================================================
call :stepHeader "5" "6" "Récapitulatif"

echo.
echo  %BLUE%┌─────────────────────────  Récapitulatif  ─────────────────────────┐%RESET%
echo  %BLUE%│%RESET%                                                                   %BLUE%│%RESET%
call :recapLine "🌿 Branche " "!currentBranch!"
if "!skipCommit!"=="0" call :recapLine "📝 Fichiers" "!changeCount! modification(s)"
if defined newVersion (
    if not "!bumpLabel!"=="skip" call :recapLine "🏷  Version " "!currentVersion! → !newVersion!"
)
if "!skipCommit!"=="0" call :recapLine "💬 Commit  " "!fullCommitMessage!"
echo  %BLUE%│%RESET%                                                                   %BLUE%│%RESET%
echo  %BLUE%└───────────────────────────────────────────────────────────────────┘%RESET%
echo.

call :ask "Confirmer le push ?" confirm
if /i not "!confirm!"=="O" goto :end_cancelled
echo.

:: ============================================================
:: ÉTAPE 6/6 : Add + Commit + Push
:: ============================================================
call :stepHeader "6" "6" "Push vers GitHub"

if "!skipCommit!"=="0" (
    call :info "Stage des fichiers..."
    git add . >nul 2>&1
    if errorlevel 1 (
        call :error "Échec de git add"
        goto :end_error
    )
    call :success "Fichiers stagés"
    
    call :info "Création du commit..."
    git commit -m "!fullCommitMessage!" >nul 2>&1
    if errorlevel 1 (
        call :error "Échec du commit"
        goto :end_error
    )
    call :success "Commit créé"
)

call :info "Push vers origin/!currentBranch!..."
git push origin !currentBranch!
if errorlevel 1 (
    call :error "Échec du push"
    call :hint "La branche distante a peut-être de nouveaux commits."
    call :hint "Essaie : git pull --rebase origin !currentBranch!"
    goto :end_error
)
call :success "Push effectué"

:: Récupère le hash du dernier commit
for /f "delims=" %%H in ('git rev-parse --short HEAD') do set "commitHash=%%H"

echo.
echo  %GREEN%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %GREEN%║%RESET%                                                                      %GREEN%║%RESET%
echo  %GREEN%║%RESET%               %BOLD%%WHITE%✨  P U S H   R É U S S I   ✨%RESET%                         %GREEN%║%RESET%
echo  %GREEN%║%RESET%                                                                      %GREEN%║%RESET%
echo  %GREEN%╚══════════════════════════════════════════════════════════════════════╝%RESET%
echo.
if defined newVersion (
    if not "!bumpLabel!"=="skip" echo    %BOLD%🏷  Version :%RESET% %CYAN%!newVersion!%RESET%
)
echo    %BOLD%🔖 Commit  :%RESET% %CYAN%!commitHash!%RESET%
echo    %BOLD%🌿 Branche :%RESET% %CYAN%!currentBranch!%RESET%
echo.

:: Proposer d'ouvrir GitHub
where gh >nul 2>&1
if not errorlevel 1 (
    call :ask "Ouvrir le dépôt sur GitHub ?" openBrowser
    if /i "!openBrowser!"=="O" gh repo view --web
)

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

:recapLine
echo  %BLUE%│%RESET%   %BOLD%%~1%RESET%  %~2
exit /b 0

:end_error
echo.
echo  %RED%╔══════════════════════════════════════════════════════════════════════╗%RESET%
echo  %RED%║%RESET%                  %BOLD%%WHITE%❌  ÉCHEC DU PUSH%RESET%                                 %RED%║%RESET%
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