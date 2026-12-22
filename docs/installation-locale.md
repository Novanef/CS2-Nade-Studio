# Installation locale — serveur CS2, Metamod, CounterStrikeSharp

Complète les autres documents du projet. Quatre étapes : le serveur dédié, Metamod:Source (la couche qui rend les plugins possibles), CounterStrikeSharp (le framework C#), puis votre plugin.

## Installation automatisée (recommandé)

`scripts/setup-server.ps1` encode les quatre étapes ci-dessous (et tous les pièges déjà rencontrés — chemin SteamCMD absolu, hook Metamod dans `gameinfo.gi`, `.vdf` CounterStrikeSharp mal placé, `sv_cheats`/practice) dans un script PowerShell idempotent :

```powershell
.\scripts\setup-server.ps1 -InstallDir D:\Documents\Github\cs2server `
    -SteamCmdExe C:\steamcmd\steamcmd.exe `
    -MetamodZip C:\downloads\mmsource-2.x-windows.zip `
    -CounterStrikeSharpZip C:\downloads\counterstrikesharp-with-runtime-windows.zip `
    -PluginBuildDir D:\Documents\Github\CS2-Nade-Studio\plugin\LineupCapturePlugin\bin\Release\net10.0
```

Il ne télécharge pas Metamod/CounterStrikeSharp lui-même (leurs URLs de release changent de version en version) — préparer les archives `.zip` en amont. Peut être relancé sans risque après une mise à jour CS2 qui casse `gameinfo.gi` — c'est d'ailleurs l'usage prévu en cas de blocage post-update. Les étapes manuelles ci-dessous restent le fallback/debug si le script échoue sur un cas non prévu.

**Config practice versionnée** : `gamemode_competitive_server.cfg` et `prac.cfg` vivent dans `server-cfg/` à la racine du repo (source de vérité), et le script les copie dans `game/csgo/cfg/` à chaque passage. Pour modifier la config practice, éditer `server-cfg/` puis relancer le script (avec `-SkipSteamCmd` pour ne pas repasser par SteamCMD). Si la copie dans `game/` a été modifiée à la main entre-temps, le script la sauvegarde en `<nom>.<horodatage>.bak` avant de la remplacer — reporter alors dans `server-cfg/` ce qu'il faut garder.

**Serveur qui refuse de démarrer (« Accès refusé » sur `cs2.exe`)** : fermer l'anti-cheat FACEIT, qui bloque tout processus nommé `cs2.exe` autre que le client lancé par Steam (voir README).

## Mettre à jour le serveur (après une mise à jour CS2)

Client et serveur dédié sont la même application Steam (730) et les mêmes fichiers. Le client Steam se met à jour tout seul : il suffit de **recopier son dossier `game/`**. C'est environ 12 minutes de copie locale (~67 Go), contre plus d'une heure de téléchargement par SteamCMD, et la version du serveur correspond forcément à celle du client. SteamCMD est à éviter : il lui arrive d'ignorer `force_install_dir`, même avec un chemin absolu, et de tout télécharger dans son propre dossier.

Serveur arrêté, et sans lancer ni mettre à jour CS2 pendant la copie :

```powershell
$client = "C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game"
$server = "D:\Documents\Github\cs2server"

# 1. Mettre l'ancien serveur de côté (il contient nos addons)
Rename-Item "$server\game" game.old

# 2. Copier le jeu du client (les replays ne servent à rien côté serveur)
robocopy $client "$server\game" /E /MT:16 /R:2 /W:2 /NFL /NDL /NP /XD "$client\csgo\replays"

# 3. Recopier Metamod, CounterStrikeSharp et notre plugin
robocopy "$server\game.old\csgo\addons" "$server\game\csgo\addons" /E /NFL /NDL /NP

# 4. Hook Metamod dans gameinfo.gi, config practice, et nouvelle version de CS#
.\scripts\setup-server.ps1 -InstallDir $server -SkipSteamCmd -SkipVerify `
    -CounterStrikeSharpZip C:\downloads\counterstrikesharp-with-runtime-windows-<version>.zip
```

Robocopy renvoie un code de sortie inférieur à 8 en cas de succès : 1 signifie « fichiers copiés », ce n'est pas une erreur.

**Mettre aussi à jour CounterStrikeSharp à chaque mise à jour du jeu.** Avec une version en retard, le serveur démarre normalement, puis crashe dès la connexion du joueur (`0xc0000005` dans `counterstrikesharp.dll` dans l'Observateur d'événements, aucune ligne de log). Comparer la FileVersion de `addons\counterstrikesharp\api\CounterStrikeSharp.API.dll` avec la dernière release (`https://api.github.com/repos/roflmuffin/CounterStrikeSharp/releases/latest`). Si CS# est déjà à jour, omettre `-CounterStrikeSharpZip`.

**Vérifier** que `ClientVersion`/`PatchVersion` de `cs2server\game\csgo\steam.inf` sont identiques à ceux du client (`$client\csgo\steam.inf`), puis démarrer le serveur et tester `curl http://localhost:5050/position` une fois connecté. Supprimer `game.old` après validation en jeu, ainsi qu'un éventuel `steamcmd\steamapps\downloading\730` laissé par un téléchargement SteamCMD interrompu.

## 1. Serveur dédié CS2 (via SteamCMD)

Contrairement à CS:GO, CS2 n'a pas d'App ID séparé pour le serveur dédié — c'est le même App ID que le client : **730**.

```powershell
steamcmd.exe +force_install_dir D:\Documents\Github\cs2server +login anonymous +app_update 730 validate +quit
```

**Toujours un chemin absolu** : SteamCMD ne résout pas fiablement un chemin relatif avec `..`. Même avec un chemin absolu, il lui arrive d'ignorer `force_install_dir` et d'installer dans `steamcmd\steamapps\common\Counter-Strike Global Offensive\game`. Il faut donc vérifier où les fichiers ont atterri. Pour une installation initiale, copier le `game/` du client Steam fonctionne aussi (voir « Mettre à jour le serveur »).

Une fois terminé, `cs2.exe` se trouve dans `cs2server\game\bin\win64\cs2.exe`.

Pour lancer un premier test :

```powershell
cs2.exe -dedicated +map de_mirage +sv_lan 1
```

`sv_lan 1` évite d'avoir besoin d'un Game Server Login Token (GSLT) — utile ici puisque le serveur n'a pas vocation à accepter des connexions extérieures, seulement la vôtre en local.

## 2. Metamod:Source

Metamod est la couche de base qui permet à CS2 de charger des plugins tiers — CounterStrikeSharp est construit dessus.

1. Télécharger le build Windows de Metamod:Source (branche 2.x dev) depuis son site officiel.
2. Extraire le dossier `addons` obtenu directement dans `cs2server\game\csgo\`.
3. Ouvrir `cs2server\game\csgo\gameinfo.gi` dans un éditeur de texte.
4. Repérer la ligne :

   ```text
   Game_LowViolence csgo_lv // Perfect World content override
   ```

5. Ajouter juste en dessous :

   ```text
   Game csgo/addons/metamod
   ```

6. Sauvegarder, relancer le serveur, puis taper dans sa console :

   ```text
   meta version
   ```

   Si Metamod est bien chargé, la commande répond avec les informations de version plutôt qu'une erreur de commande inconnue. La ligne `[META] Loaded N plugins.` au tout début du log indique combien de plugins Metamod a lui-même découverts au démarrage — voir l'étape suivante pour ce qui compte comme un plugin ici.

**Piège connu** : chaque mise à jour de CS2 réécrit `gameinfo.gi` et efface cette ligne. Il faut la rajouter après chaque mise à jour du jeu, avant que les plugins ne fonctionnent à nouveau.

## 3. CounterStrikeSharp

1. Télécharger la version **« with runtime »** pour Windows depuis les releases GitHub de CounterStrikeSharp (la version « with runtime » inclut le runtime .NET, pas besoin de l'installer séparément).
2. Extraire l'archive dans `cs2server\game\csgo\addons\` — elle fusionne avec le dossier `metamod` déjà présent plutôt que de le remplacer.
3. **Point critique, source d'un incident vécu sur ce projet** : l'archive dépose un fichier `counterstrikesharp.vdf` directement dans `cs2server\game\csgo\addons\`. C'est le **mauvais emplacement** — Metamod ne scanne que son propre dossier (`addons\metamod\`, ou la valeur de `mm_basedir`) pour découvrir les plugins à charger automatiquement via leurs `.vdf`. Un `.vdf` de plugin laissé à la racine de `addons\` est silencieusement ignoré : pas d'erreur, juste `[META] Loaded 0 plugins.` au démarrage, et CounterStrikeSharp ne charge jamais — symptôme facilement confondu avec une incompatibilité moteur. **Déplacer `counterstrikesharp.vdf` dans `cs2server\game\csgo\addons\metamod\`** avant de relancer le serveur.
4. Relancer le serveur, puis vérifier dans la console :

   ```text
   css_plugins list
   ```

   CounterStrikeSharp doit apparaître dans la liste. Vérifier aussi tôt dans le log que `[META] Loaded 1 plugin.` (ou plus, selon les autres plugins Metamod installés) apparaît — pas `0 plugins`.

## 4. Déployer votre plugin

Une fois `LineupCapturePlugin` compilé (voir `structure-plugin-cs2sharp.md`) :

1. Copier le dossier de sortie de compilation (contenant le `.dll`) dans :

   ```text
   cs2server\game\csgo\addons\counterstrikesharp\plugins\LineupCapturePlugin\
   ```

2. Relancer le serveur.
3. Vérifier avec `css_plugins list` que `Lineup Capture API` apparaît, chargé sans erreur.
4. Tester le point d'accès depuis un navigateur ou `curl` pendant que vous êtes connecté en jeu :

   ```powershell
   curl http://localhost:5050/position
   ```

   Une réponse JSON avec vos coordonnées confirme que toute la chaîne fonctionne, du serveur jusqu'à l'application.

## 5. CS2-Bot-Controller (page Replay)

La page Replay du menu radio (enregistrer une séquence, la faire rejouer par un bot) s'appuie sur [CS2-Bot-Controller](https://github.com/XBribo/CS2-Bot-Controller) (XBribo, **AGPL-3.0**) : enregistrement et rejeu de tous les inputs (déplacements subtick, visée, tir, grenades, changements d'arme). C'est un composant séparé, installé à côté de notre plugin, que celui-ci pilote uniquement par ses commandes (`css_record`, `css_stoprecord`, `css_replay <slot>`, `css_stopreplay <slot>`) — aucune référence à son API, pour ne pas lier notre code MIT à l'AGPL.

1. Télécharger depuis les releases GitHub les deux archives Windows : `BotController-MM-windows-<version>.zip` (plugin Metamod) et `BotController-CSS-API-<version>.zip` (pont CounterStrikeSharp).
2. Les passer à `scripts\setup-server.ps1` (`-BotControllerMmZip <zip MM> -BotControllerCssZip <zip CSS-API>`, toujours ensemble), qui les extrait dans `cs2server\game\csgo\`. À la main : extraire les deux au même endroit. Elles déposent `addons\BotController\`, `addons\metamod\BotController.vdf`, `addons\counterstrikesharp\plugins\BotControllerImpl\` et `addons\counterstrikesharp\shared\BotControllerApi\`. Serveur arrêté : `BotController.dll` est verrouillé tant qu'il tourne.
3. Relancer le serveur ; `bc_status` en console doit répondre.

**Après une mise à jour de CS2**, BotController dépend de signatures mémoire du jeu (suivies par le projet) : si le replay ne marche plus, vérifier qu'une nouvelle version est sortie.

**`core.json` de CounterStrikeSharp** : `FollowCS2ServerGuidelines` doit être à `false`, sinon CS# refuse de donner au bot un couteau autre que celui de base (`GiveNamedItem`), et le bot ne rejoue pas les coups de couteau d'un joueur qui a un couteau à skin. `setup-server.ps1` le règle (étape « Config CounterStrikeSharp »), y compris après une mise à jour de CS#.

## Points d'attention

- **`gameinfo.gi` à refaire après chaque mise à jour CS2** — le point de friction le plus fréquent signalé par la communauté.
- **GSLT non nécessaire** pour un usage strictement local avec `sv_lan 1` — à réserver au jour où vous voudriez ouvrir le serveur à d'autres joueurs.
- **Port 5050 libre** — si un conflit survient avec un autre logiciel sur la machine, changer le port dans le plugin (voir `structure-plugin-cs2sharp.md`) et dans la configuration de l'application.
- **Redémarrage requis** après chaque changement (Metamod, CounterStrikeSharp, plugin) — CS2 ne recharge pas ces couches à chaud de façon fiable.
