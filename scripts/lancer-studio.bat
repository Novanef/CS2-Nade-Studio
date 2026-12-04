@echo off
rem Lance le serveur CS2 dedie local (avec le plugin) puis l'application CS2 Nade Studio.
rem Rappel : quitter l'anti-cheat FACEIT avant, sinon "Acces refuse" sur cs2.exe.

set "REPO=%~dp0.."
set "SERVER=D:\Documents\Github\cs2server\game\bin\win64"

rem Le plugin ecoute sur le port 5050 : s'il est deja ouvert, le serveur tourne deja.
netstat -ano -p TCP | findstr /R /C:":5050 .*LISTENING" >nul
if not errorlevel 1 (
    echo Serveur deja lance ^(port 5050 ouvert^), on ne le relance pas.
    goto app
)

echo Demarrage du serveur dedie (fenetre reduite)...
start "CS2 serveur dedie" /min /D "%SERVER%" cs2.exe -dedicated +map de_mirage +sv_lan 1 +sv_hibernate_when_empty 0 || (
    echo Echec du lancement du serveur. FACEIT AC est-il ouvert ?
    pause
    exit /b 1
)

:app
echo Demarrage de l'application...
cd /d "%REPO%\app"
python main.py
if errorlevel 1 pause
