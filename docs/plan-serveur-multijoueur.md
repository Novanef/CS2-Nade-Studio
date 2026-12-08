# Plan — serveur de practice multijoueur

Statut : **plan, rien d'implémenté** (rédigé le 2026-12-09). Objectif : faire tourner le plugin sur un serveur CS2 **distant**, partagé par plusieurs joueurs en même temps, chacun avec son application Nade Studio lancée sur son PC et synchronisée avec le serveur.

Aujourd'hui, tout repose sur un serveur **local** et **un seul joueur humain** (voir CLAUDE.md). Ce plan liste ce qui doit changer, dans l'ordre où le faire.

## Ce qui ne change pas

- **Capture d'écran** : toujours locale, chaque app capture la fenêtre CS2 de son propre joueur (`mss`/`PrintWindow`, `app/core/capture.py`).
- **Menu radio et HUD en jeu** : le fichier `radiopanel.txt` est déjà générique, et l'API du HUD (`custom_hud_layout`) est déjà « par joueur » (`SetDialogVariableStringForPlayer`, `SetHasClassForPlayer`). Seul l'état derrière (page du menu, ligne d'état…) devient par joueur.
- **File d'actions app ↔ plugin** (`GET /menu/actions`, `POST /hud/status`) : même principe, une file par joueur.

## Décisions déjà prises

- **Identification du joueur par l'app, sans appairage** : l'app lit le compte Steam connecté sur le PC (registre `HKCU\Software\Valve\Steam\ActiveProcess\ActiveUser` = account ID, SteamID64 = `76561197960265728 + account ID`) et l'envoie avec chaque requête.
- **Contrôle par adresse IP** : le plugin n'accepte une requête annoncée « SteamID X » que si elle vient de la même IP publique que la connexion de jeu du joueur X. Limites acceptées : deux joueurs d'un même foyer partagent l'IP (l'un pourrait usurper l'autre) ; un VPN ou un routage différent entre jeu et app fait refuser les requêtes.
- **Pas de ticket d'authentification Steam** (SDK Steamworks côté app + clé API côté serveur) tant que le serveur reste entre amis ; à reconsidérer s'il devient public.

## Décisions prises le 2026-12-09

1. **Bibliothèque de lineups : A** — chacun garde sa bibliothèque locale ; le serveur ne sert qu'à s'entraîner ensemble (une bibliothèque partagée serait un projet séparé).
2. **Changement de carte : par vote** des joueurs humains connectés (voir étape 3).
3. **Hébergement : Linux** (voir étape 7).

## Question ouverte

4. **Visibilité de l'addon Workshop** : recommandé **non répertorié** (accessible par lien, absent de la recherche) plutôt que public ; les deux passent la modération et ne changent rien pour les joueurs du serveur, à condition qu'un item non répertorié se télécharge bien chez un autre compte via MultiAddonManager — **non vérifié**, à tester à l'étape 8 (sinon : public).

## Étapes

### 0. Reformuler les règles du projet

CLAUDE.md impose aujourd'hui : un seul joueur humain, Windows uniquement, aucune fonctionnalité de position/téléportation « en dehors du serveur local ». À reformuler explicitement avant tout code :

- **Sécurité** : la règle vise la triche en vraie partie. Nouvelle formulation proposée : « position et téléportation uniquement sur un serveur de practice que l'utilisateur administre (local ou distant), jamais pendant une vraie partie ».
- **Plusieurs joueurs humains** : l'état du plugin est par joueur (étape 1).
- **Windows uniquement** : maintenu pour l'app et le client ; à lever pour le **serveur** si l'hébergement est sous Linux (étape 7).

### 1. Plugin : état par joueur

Tout l'état « du joueur » est aujourd'hui global. Le regrouper dans une session par joueur, indexée par SteamID64, créée à la connexion et supprimée à la déconnexion :

| État actuel (global) | Fichier | Par joueur |
|---|---|---|
| `_menu` (page du menu radio, menu ouvert) | `LineupCapturePlugin.cs` | oui |
| `_hudStatus`, `_hudLineup*` (ligne d'état, carte du lineup) | `LineupCapturePlugin.cs` | oui |
| `_appActions` (file des actions de l'app) | `LineupCapturePlugin.cs` | oui |
| `_grenades` (dernier lancer, dernière détonation, `.last`) | `GrenadeTracker.cs` | oui |
| `_bots` (bots placés et leurs angles) | `BotRoster.cs` | oui, + **propriétaire** de chaque bot |
| état de capture (`HideHUD` d'origine, convars) | `HttpApiServer.cs`, `Models/CaptureState.cs` | oui |
| `_fireDamage` (dégâts de feu cumulés) | `GrenadeTracker.cs` | par lanceur |

Les recherches « premier humain trouvé » sont à remplacer par « le joueur de cette session » : `HttpApiServer.cs` (5 endroits : position, téléportation, préparation/restauration de capture, HideHUD) et `LineupCapturePlugin.cs` (2 endroits : état de l'app, dégâts de feu).

Tests : la session et son cycle de vie sont de la logique pure, testables comme `RadioMenu`/`BotRoster` (création, déconnexion, réutilisation d'un slot par un autre joueur).

### 2. API HTTP : ouverture au réseau et identification

- **Écoute réseau** : `HttpListener` écoute aujourd'hui `http://localhost:5050/`. L'ouvrir à toutes les interfaces (port configurable), derrière un **reverse proxy HTTPS** (Caddy ou nginx) plutôt que de gérer TLS dans le plugin.
- **Identification** : en-tête `X-Steam-Id` sur chaque requête ; le plugin retrouve le joueur connecté correspondant, compare l'IP de la requête (`X-Forwarded-For` posé par le proxy) à celle de la connexion de jeu (`CCSPlayerController.IpAddress`, sans le port), et répond 403 sinon. Joueur non connecté → 404.
- **Routes par joueur** : `/position`, `/teleport`, `/capture/prepare`, `/capture/restore`, `/grenades/last-detonation`, `/menu/actions`, `/hud/status` agissent sur le joueur identifié.
- **Routes de diagnostic** (`/debug/*`, dont `/debug/cmd` qui exécute n'importe quelle commande serveur) : désactivées par défaut, ou réservées à un administrateur (liste de SteamID dans la config).
- **Limitation de débit** basique (l'app sonde `/menu/actions` toutes les 150 ms par joueur : ~7 requêtes/s/joueur, à tolérer).

### 3. Actions qui touchent tout le serveur

| Action | Problème | Proposition |
|---|---|---|
| `.changelevel` / page Cartes / « Carte du lineup » | change la carte de tous | **vote** : la demande d'un joueur ouvre un vote (annonce dans le chat et sur le HUD de chacun, réponse par une touche du menu radio), adopté à la majorité des joueurs humains connectés, expiration après ~20 s ; un joueur seul sur le serveur change directement. Logique du vote en code pur testé (comme `RadioMenu`) |
| `.botclear`, `.botkick` | retirent les bots des autres | n'agir que sur **ses** bots (propriétaire, étape 1) |
| `.botplace`, `.botadd` | prennent un bot de l'équipe, peut-être celui d'un autre | ne reprendre que ses bots, ou des bots libres |
| `.clearnades` | efface toutes les grenades | n'effacer que les projectiles et effets **lancés par le joueur** (`Thrower`/propriétaire de l'entité) |
| Masquage pendant une capture | supprime toutes les grenades et fumées en jeu (`HideEffectsForCapture`, `.Remove()` à chaque tick) | ne retirer que celles du joueur qui capture ; limite : une fumée déjà détonée d'un autre joueur reste visible sur la capture (effet de particules côté client, impossible à masquer après coup) |
| `sv_cheats 1` (téléportation `setpos`/`setang`) | vaut pour tout le serveur (noclip, etc. pour tous) | acceptable sur un serveur de practice entre amis ; à documenter |
| Tir allié à 100 % (stats sur bot) | les joueurs se blessent entre eux | acceptable en practice, ou mettre les joueurs dans des équipes séparées |

### 4. HUD et menu radio

- `HudLayout.Show`/`SetVisible` reçoivent déjà le joueur : il suffit de leur passer l'état de **sa** session.
- `RefreshHud` est appelé pour le joueur concerné par l'action (déjà le cas), et `OnAppStatus` pour le joueur identifié par la requête (au lieu du premier humain).
- Rien à changer dans `hud-addon/` (mise en page et menu radio).

### 5. Application

- **Adresse du serveur** configurable (aujourd'hui `localhost` codé en dur dans `app/core/plugin_client.py`) : réglage dans l'app, `https://…`.
- **SteamID** lu au démarrage (registre `ActiveUser`), envoyé en `X-Steam-Id` par `plugin_client` ; message clair si Steam n'est pas lancé ou si le compte ne correspond à aucun joueur connecté.
- **Latence** : sur internet, chaque requête prend des dizaines de millisecondes.
  - le délai de masquage avant capture (`_HUD_HIDE_DELAY_SECONDS = 0.35`, `app/core/capture.py`) devra sans doute augmenter du temps aller-retour ;
  - les délais d'attente (`DEFAULT_TIMEOUT = 2.0`) restent raisonnables ;
  - le sondage du menu (150 ms) reste acceptable.
- **Bibliothèque** : version A retenue, rien ne change.

### 6. Addon Workshop

- Passer l'item 3850863800 en **non répertorié** ou **public** et attendre la modération (un item privé n'est pas téléchargeable par les autres joueurs).
- MultiAddonManager sur le serveur distant (`mm_client_extra_addons`), comme aujourd'hui en local.
- Chaque mise à jour de l'addon repasse par la modération : regrouper les changements.

### 7. Hébergement

- **Linux (retenu)** : serveur CS2 dédié via SteamCMD (le bug de `force_install_dir` noté dans CLAUDE.md est propre à notre installation Windows), Metamod, CounterStrikeSharp et MultiAddonManager en versions Linux, plugin compilé tel quel (.NET, `net10.0`). Scripts d'installation à écrire en bash (les nôtres sont en PowerShell) — d'où la règle « Windows uniquement » à lever pour le serveur.
- *(écarté : Windows — réutiliserait `scripts/setup-server.ps1`, mais offres plus rares et plus chères.)*
- **Réseau** : ports UDP 27015 (jeu) et TCP 443 (API via le proxy) ouverts ; `sv_lan 0` ; un **jeton GSLT** (Game Server Login Token, lié à un compte Steam) pour un serveur joignable depuis internet.
- **Mises à jour CS2** : le serveur doit suivre chaque mise à jour du jeu, ainsi que CS# et MultiAddonManager (voir la procédure locale dans `docs/installation-locale.md`), sous peine de refuser les clients ou de crasher.

### 8. Tests et mise en service

1. Tests unitaires des sessions par joueur et de l'identification (SteamID + IP, cas refusés).
2. Test local à deux joueurs : un deuxième PC sur le réseau local (ou un compte Steam secondaire), même serveur dédié local ouvert au réseau.
3. Test sur le serveur distant avec un ami : capture, téléportation, menu, bots, changement de carte.

## Risques

- **Effort** : étapes 1 à 3 = refonte du plugin (c'est l'essentiel du travail) ; 5 et 7 = moyen ; la bibliothèque partagée (B) serait un projet à part.
- **Sécurité** : l'API distante permet de téléporter un joueur et d'exécuter des actions en jeu ; le contrôle par IP suffit entre amis, pas pour un serveur public.
- **Maintenance** : un serveur distant à mettre à jour à chaque patch CS2 (jeu, CS#, MultiAddonManager), là où le local se met à jour depuis le client.
- **Captures** : les effets visuels d'autres joueurs (fumées détonées) peuvent apparaître sur une capture.
