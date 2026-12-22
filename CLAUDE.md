# CS2 Nade Studio

Application compagnon Windows pour consulter et créer des lineups de grenades CS2 sur un écran secondaire. Voir `docs/` pour le détail complet ; ce fichier ne couvre que ce qu'il faut garder en tête à chaque session.

## Structure du repo (monorepo)

```text
app/         Application Python + pywebview (fenêtre principale)
hud-addon/   Addon Workshop « nadestudio » : HUD en jeu + menu radio (sources Panorama)
plugin/      Plugin CounterStrikeSharp en C# (serveur CS2 dédié local)
server-cfg/  Config practice du serveur (source de vérité, copiée par scripts/setup-server.ps1)
scripts/     setup-server.ps1 (installation/mise à jour du serveur), build
docs/        Documentation détaillée (voir ci-dessous)
```

## Documentation détaillée

- `docs/structure-donnees-lineups.md` — modèle de données (Map, Lineup, Waypoint)
- `docs/architecture-technique-lineups.md` — vue d'ensemble des composants et de leurs échanges
- `docs/structure-plugin-cs2sharp.md` — structure interne du plugin
- `docs/installation-locale.md` — installation et **mise à jour** du serveur dédié, Metamod, CounterStrikeSharp

Toujours consulter le document pertinent avant de modifier une zone qu'il couvre, plutôt que de redéduire l'architecture depuis le code seul.

## Contraintes à respecter systématiquement

- **Windows uniquement.** Ne pas ajouter de code ou de dépendance spécifique à Linux/macOS.
- **Thread safety côté plugin** : toute lecture ou modification d'entité déclenchée depuis le serveur HTTP embarqué passe par `Server.NextFrame(...)` (sûr depuis n'importe quel thread). Jamais d'accès direct aux entités depuis le thread HTTP.
- **`.ConfigureAwait(false)` sur tous les `await` de `HttpApiServer.cs`** : la boucle HTTP est lancée depuis `Load()` (thread principal du jeu) ; sans ça, une continuation tente de revenir sur le thread principal et bloque tout le serveur.
- **Pas de fenêtre de l'app par-dessus le jeu.** L'état de la création en jeu s'affiche dans le **HUD en jeu** (fourni par le plugin et l'addon `hud-addon/`), plus dans une fenêtre de l'app (ancien overlay retiré).
- **Capture d'écran via `mss`**, jamais via le jeu ou le plugin (le serveur n'a aucun accès au rendu du client).
- **Déclenchement par le menu radio en jeu, pas au clic ni par raccourci global**, pendant la création : capture, test et lineup précédent/suivant sont des actions du menu radio (page Lineups), comme le parcours des spawns (page Spawns), exécutées par l'app via `GET /menu/actions` ; le focus reste sur CS2. Plus de `keyboard.add_hotkey` (raccourcis F9/F6/F7/PgPréc/PgSuiv retirés : ils entraient en conflit avec le pavé numérique).
- **Un seul joueur humain supposé** sur le serveur local.
- **Aucune fonctionnalité basée sur la lecture ou la téléportation de position en dehors du serveur local.** Ne jamais proposer ou implémenter une fonctionnalité qui présupposerait l'accès à la position d'un joueur pendant une vraie partie.

## Canal application ↔ plugin

HTTP local, port 5050 par défaut (configurable si conflit) :

- `GET /position` → position et angle de vue actuels du joueur
- `POST /teleport` → déplace le joueur vers une position et un angle donnés
- `POST /teleport/spawn` → téléporte sur un spawn avec l'angle d'apparition du jeu (entité `info_player_*` la plus proche, `SpawnLocator`) — page Spawns du menu radio (`menu_spawn`, `core/spawns.py`)
- `POST /equip` → met en main la grenade d'un lineup (donnée si absente ; molotov ou incendiaire selon le camp du **lineup**, l'autre grenade de feu est retirée, `GrenadeWeapon`), appelé après chaque téléportation vers un lineup (`try_equip_grenade`, échec ignoré)
- `GET /status` → carte chargée par le serveur (vérifiée avant une téléportation)
- `GET /grenades/last-detonation` → dernière détonation de grenade du joueur (point d'impact des lineups, voir `app/core/impact.py`)
- `/capture/prepare`, `/capture/restore` → masquage HUD/grenades/trajectoires (et du HUD Nade Studio) pendant un screenshot
- `GET /menu/actions?after=N` → actions du menu radio en jeu destinées à l'app (capture, test, lineups, spawns) ; l'app non sondée depuis 2 s est considérée fermée et le HUD le signale, sondées toutes les 150 ms (`core/hud.py`, `MenuActionPoller`)
- `POST /hud/status` → état de l'app (état, message, lineup en cours) affiché par le HUD en jeu
- `/debug/entities?contains=...`, `/debug/spawns`, `/debug/cmd`... → diagnostic

Sans joueur connecté, le serveur hiberne et les requêtes tardent : lancer avec `+sv_hibernate_when_empty 0` pour tester l'API seule. `HttpApiServer` renvoie une 500 après 5 s si le thread principal ne répond pas.

## Licence

Le repo entier est en MIT, y compris `plugin/` — CounterStrikeSharp (GPLv3) accorde une exception explicite pour les plugins qui référencent ses packages publiés. Ne pas changer la licence du plugin sans revérifier ce point.

## Serveur dédié : mise à jour après une update CS2

Procédure complète dans `docs/installation-locale.md` (section « Mettre à jour le serveur »). L'essentiel :

- **Ne pas passer par SteamCMD** : il ignore `force_install_dir` (même avec un chemin absolu) et télécharge ~67 Go dans son propre dossier. **Copier le dossier `game/` du client Steam** (`C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game`) vers `cs2server\game` : client et serveur sont la même application (730), ~12 min en local, et la version correspond forcément à celle du client.
- Ancien `game/` renommé en `game.old`, puis recopier `csgo/addons/` depuis `game.old` (Metamod, CS#, plugin) et relancer `setup-server.ps1 -SkipSteamCmd -SkipVerify` (hook `gameinfo.gi`, config practice depuis `server-cfg/`).
- **Mettre aussi à jour CounterStrikeSharp** (archive « with runtime », via `-CounterStrikeSharpZip <zip>`) : une version de CS# en retard sur le jeu fait crasher le serveur à la connexion du joueur (`0xc0000005` dans `counterstrikesharp.dll`, sans log). Comparer la FileVersion de `addons/counterstrikesharp/api/CounterStrikeSharp.API.dll` à `https://api.github.com/repos/roflmuffin/CounterStrikeSharp/releases/latest`.
- **Vérifier la version** en comparant `game/csgo/steam.inf` (`ClientVersion`/`PatchVersion`) du serveur et du client — pas via l'API Steam `UpToDateCheck`, qui s'est déjà trompée. « Client pas à jour » à la connexion = serveur en retard.
- **Serveur bloqué au démarrage sans erreur** : bisection — retirer notre plugin d'abord (c'était déjà lui une fois, cf. `ConfigureAwait`), puis la ligne Metamod de `gameinfo.gi`. Vérifier aussi que `counterstrikesharp.vdf` est bien dans `addons/metamod/` (sinon `[META] Loaded 0 plugins.`, CS# ignoré silencieusement).
- **« Accès refusé » sur `cs2.exe`** : quitter l'anti-cheat FACEIT.

## Solutions techniques retenues (ne pas re-chercher)

### Plugin

- **Angle de vue** : lire `pawn.EyeAngles` (pas `AbsRotation`, dont le pitch reste à 0). `AbsOrigin.Z` = pieds (~63 unités sous les yeux).
- **Téléportation** : `setpos`/`setang` via `player.ExecuteClientCommandFromServer` (`PlayerTeleport.SetPosAng`), jamais `pawn.Teleport()` qui penche le corps dès que le pitch est non nul (limitation moteur). Nécessite `sv_cheats 1`, remis à 0 par le mode compétitif → forcé dans `server-cfg/gamemode_competitive_server.cfg`.
- **Noclip** : la commande `noclip` ne change que `m_nActualMoveType` (`pawn.ActualMoveType`), `m_MoveType` reste à `WALK` → lire `ActualMoveType` pour savoir si le joueur est en noclip (indicateur du menu Mouvement).
- **Champs réseau** : modifier un champ schema (`HideHUD`, `Health`, `ArmorValue`...) ne suffit pas, il faut `Utilities.SetStateChanged(entité, "Classe", "m_champ")` pour que le client le reçoive.
- **Masquage pendant une capture** (`PrepareCapture`/`RestoreCapture`, état dans `Models/CaptureState.cs`) : `HideHUD` + `SetStateChanged` ; argent via `ReplicateConVar("mp_maxmoney", "0")` ; grenades/fumée/feu supprimés à chaque tick via `Listeners.CheckTransmit` (`.Remove()` sur `*_projectile` et `inferno`) ; caméra/aperçu/ligne de trajectoire et impacts via `sv_grenade_trajectory_prac_pipreview`, `sv_grenade_trajectory_prac_trailtime`, `sv_showimpacts`, lus/écrits par `StringValue` (`sv_grenade_trajectory` n'existe pas sur ce build). Limite acceptée : léger fondu client à l'extinction d'un molotov. Les commandes `cl_*` et `point_clientcommand` ne marchent pas depuis le serveur.
- **`.botplace`** : `setpos`/`setang` ; crouch via `CCSPlayer_MovementServices` reconstruit depuis le `Handle` (`DuckAmount`, `Bot.IsCrouching`, appliqués avec `AddTimer` 0.05/0.1 s) ; bot figé par `MOVETYPE_NONE` + `Bot.IsSleeping = true` ; `setang` ne change pas la visée interne de l'IA (`Bot.LookYaw`/`LookPitch`) et tout dégât (ou flash) **réveille** le bot, qui pivote alors vers cette visée → aligner `LookYaw`/`LookPitch` au placement et, après chaque dégât, rendormir + réaligner + `setang` (`RestoreBotAngles`, angles mémorisés dans `BotRoster`) ; angles d'un bot lisibles via `/debug/player_positions` ; arme : `SetMoney(bot, 0)` puis `GiveNamedItem(weapon.GetVData<CCSWeaponBaseVData>().Name)` — `DesignerName` est fusionné après spawn (m4a1/m4a1-s, hkp2000/usp-s...). Silencieux retiré/remis non répercuté.
- **Arme en main** (`/equip`) : `use weapon_xxx` est sans effet (`ExecuteClientCommand` comme `ExecuteClientCommandFromServer`) et forcer `m_hActiveWeapon` côté serveur donne un bug visuel ; `slotN` via `ExecuteClientCommand` marche, et `slot4` fait défiler les grenades → envoyé jusqu'à la bonne (`EquipGrenadeAsync`). Diagnostic : `/debug/weapons`, `/debug/clientcmd?mode=client|server&cmd=...`.
- **Temps de vol** (`FlightTimer.cs`, testé) : chronométré à l'apparition du projectile (`OnEntitySpawned`, couvre `.rethrow` qui n'émet pas `grenade_thrown` ; lanceur `Thrower.OriginalController` vérifié au tick suivant) jusqu'à l'événement de détonation, apparié au plus ancien lancer du même type (les événements ne donnent pas toujours le projectile).
- **Wallhack** (`.wh`, `Wallhack.cs`) : pas de wallhack intégré pour un joueur vivant (`spec_show_xray` = spectateurs), et un glow posé sur le pawn est ignoré par le client → deux `CDynamicProp` par bot, séquence du plugin `oqyh/cs2-esp-players-goldkingz` : retirer `EF_IN_STAGING_LIST` (bit 2 de `CBodyComponent.SceneNode.Owner.Entity.Flags`) **avant** `SetModel` (sinon assertion moteur + minidump ~1,6 s → joueur déconnecté), puis `SetModel`, `DispatchSpawn`, glow réglé après (`GlowType 3`, `GlowTeam -1`) ; relais `kRenderNone` suivi par `FollowEntity "!activator"` du pawn, prop au glow (alpha 1) suivant le relais. Échecs : modèle en keyvalue au spawn (FollowEntity n'accroche pas), `SetParent` (glow disparu). Recréés au spawn, retirés à la mort ; non transmis pendant une capture (`CheckTransmit`). Diagnostic : `/debug/wallhack`.
- **Stats sur bot** (`GrenadeTracker.cs`, logique pure testée par `plugin/LineupCapturePlugin.Tests`) : PV internes du bot à 10000 pour que `dmg_health` de `player_hurt` donne les vrais dégâts, friendly fire à 100 % dans `server-cfg/`. Couleurs du chat : pas de jaune/orange/sable (illisible sur les cartes sableuses).
- **Replay par bot** (page Replay, détail dans `docs/structure-plugin-cs2sharp.md`) : CS2-Bot-Controller (AGPL-3.0, installé à part, piloté par ses commandes seulement) enregistre et rejoue les inputs, par **identifiant d'arme** (`m_iItemDefinitionIndex`) → identifiants alignés sur ceux du joueur, inventaire et sol gérés par nous. `CreateEntityByName` + `DispatchSpawn` d'une arme **plante le serveur** : arme donnée à un bot puis lâchée (`DropActivePlayerWeapon`, arme rendue active avant). `core.json` : `FollowCS2ServerGuidelines false` (couteaux à skin). Bot rangé entre deux replays : `MOVETYPE_NONE` n'arrête pas la gravité → `pawn.Teleport` à chaque tick ; équipe adverse + non transmis (radar).
- **Version de CS#** : `CounterStrikeSharp.API` cible `net10.0` (depuis 1.0.371).

### HUD en jeu et menu radio (`hud-addon/`, en cours)

- **HUD** : entité `custom_hud_layout` créée à la volée par le plugin (`HudLayout.cs`, API native CS# ≥ 1.0.374) ; `StrLayout` = chemin du fichier **source** `.xml` (pas `.vxml`/`.vxml_c` : rien ne s'affiche, sans erreur) ; créée au début d'un round ; état par joueur renvoyé quelques secondes après le spawn. Sources dans `hud-addon/`, compilées par `scripts/build-hud-addon.ps1` (`resourcecompiler.exe` des Workshop Tools, `-f` obligatoire sinon une feuille de style modifiée seule n'est pas recompilée) vers `game/csgo_addons/nadestudio/`. Publié par le CLI du CS2 Workshop Manager d'Angel (`publish_rules.txt` : `resource/ui` absent des `VpkDirectories`), livré au client par MultiAddonManager (`mm_client_extra_addons`).
- **Pages du menu radio** (`RadioMenu.cs`) : menu central sur deux pages — 1/2 : Lineups, Practice, Bots, Mouvement (checkpoint `.cp`/`.tp`, `.noclip`) ; 2/2 : Cartes, Spawns, Replay. Les bascules (wallhack — activé par défaut —, enregistrement, boucle, noclip) affichent leur état réel (✔ ON / ✘ OFF, `MenuToggles`), revérifié toutes les 0,2 s. La touche 9 d'une page revient à la page du menu central d'où elle s'ouvre.
- **Menu radio paginé** (modèle Movement Hub) : `radiopanel.txt` = un seul groupe générique sur les 4 touches radio, 1–4 `slotN; radio`, 5–9 `say .r5`…`.r9; radio`, libellés vides ; le plugin décide de l'action selon la page (`RadioMenu.cs`, testé) et le HUD affiche les libellés. Le HUD est **opaque** et recouvre le menu natif (`#HudRadio` à `0px 460px` + marges ; mesuré en jeu : y ≈ 521–795 en 1080p, le HUD est calé en bas à 805 et sa hauteur suit son contenu) : `m_iHideHUD` (bit 16) le masque mais il réapparaît à chaque réouverture. Le HUD se masque quand le jeu pose `HUD_CHAT_VISIBLE`, `HUD_SCOREBOARD_VISIBLE`… sur un ancêtre. 9 entrées max sur 1–9 (0 ferme le menu, une 10ᵉ tombe sur une touche lettre). Un `radiopanel.txt` en vrac dans le client est ignoré (le fichier existe dans les VPK) : il faut un **addon monté**. Une entrée `say a b` arrive en plusieurs arguments : lire `ArgString` (`ChatText`).
- **Rechargement à chaud du plugin** : après plusieurs rechargements, comportements incohérents sans erreur dans les logs (commandes traitées par une ancienne instance, serveur figé) → **redémarrer le serveur avant de conclure à un bug**. `FindAllEntitiesByDesignerName` est très lent (458 ms observés) : parcourir `Utilities.GetAllEntities()` une fois.
- **Test local sans publier** : client lancé via les Workshop Tools avec l'addon `nadestudio` (addons « à plat » réservés au mode outils), serveur relancé avec `-insecure`, puis `connect 127.0.0.1:27015`. Piège : la console des Workshop Tools (VConsole) peut s'attacher au **serveur** dédié — un `connect` tapé dedans arrête la partie du serveur (`NETWORK_DISCONNECT_LOOPDEACTIVATE`, port fermé, plugin en 500). Relancer le serveur remet VConsole sur le client.
- **Le serveur ne peut pas ouvrir le menu radio** : `radio` n'a que le flag `[client]`, refusé par `ExecuteClientCommand` ; un `point_script` créé à la volée ne s'exécute pas (et a coïncidé avec un blocage du serveur). Le joueur l'ouvre une fois avec sa touche radio.

### App

- **Capture limitée à la fenêtre CS2** : `PrintWindow(hwnd, ..., PW_RENDERFULLCONTENT)` + `GetDIBits`, encodage PNG par `mss.tools.to_png` (`_capture_window_rgb()` dans `app/core/capture.py`) — un grab de région capturerait les fenêtres superposées (CS2 est en plein écran sans bordure). Fenêtre trouvée par `EnumWindows` + titre `"Counter-Strike 2"`, en excluant le processus lancé avec `-dedicated`. Viseur magenta redessiné par l'app (celui du jeu est masqué).
- **Radars** : images et calibration depuis [`MurkyYT/cs2-map-icons`](https://github.com/MurkyYT/cs2-map-icons), 10 cartes (`app/data/maps.json`). `px = (x - posX) / scale`, `py = (posY - y) / scale` (image 1024×1024). Niveau inférieur de Nuke non géré.
- **Assets dans pywebview** : chemins `../` bloqués par le serveur de fichiers interne → data URI via `Api.get_asset_data_url`.
- **Radar carré maximal** : calculé en JS (`fitRadarFullscreenSquare` dans `main.js`), pas de solution CSS fiable.
- **`evaluate_js` est synchrone** : les fonctions JS appelées depuis Python (ex. `window.selectAdjacentLineup`) ne doivent pas dépendre d'une Promise.
