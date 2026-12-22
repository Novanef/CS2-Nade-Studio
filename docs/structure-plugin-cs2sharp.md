# Structure du plugin serveur — CounterStrikeSharp

Complète `architecture-technique-lineups.md`. Ce document détaille l'organisation interne du plugin qui tourne sur le serveur CS2 dédié local, et qui expose le canal HTTP utilisé par l'application.

## Arborescence

```
LineupCapturePlugin/
├── LineupCapturePlugin.csproj
├── LineupCapturePlugin.cs      (point d'entrée du plugin)
├── HttpApiServer.cs            (serveur HTTP embarqué)
└── Models/
    ├── PositionResponse.cs
    └── TeleportRequest.cs
```

## Contrainte centrale : deux threads qui ne se mélangent pas

Le plugin doit faire cohabiter deux mondes :

- **Le thread principal du jeu**, sur lequel tournent les entités (joueur, position, téléportation) — c'est le seul endroit où on a le droit de les lire ou de les modifier.
- **Un thread HTTP en arrière-plan**, qui écoute les requêtes de l'application à tout moment, indépendamment du tick du jeu.

CounterStrikeSharp fournit `Server.NextFrame(callback)` pour planifier l'exécution d'un morceau de code sur le thread principal, au prochain tick. Toute lecture ou modification d'entité déclenchée par une requête HTTP passe donc par ce mécanisme — jamais d'accès direct depuis le thread HTTP.

## Le plugin principal

```csharp
using CounterStrikeSharp.API.Core;

public class LineupCapturePlugin : BasePlugin
{
    public override string ModuleName => "Lineup Capture API";
    public override string ModuleVersion => "0.1.0";

    private HttpApiServer? _server;

    public override void Load(bool hotReload)
    {
        _server = new HttpApiServer(port: 5050);
        _server.Start();
    }

    public override void Unload(bool hotReload)
    {
        _server?.Stop();
    }
}
```

## Le serveur HTTP embarqué

Utilise `HttpListener` (.NET standard, aucune dépendance externe) plutôt qu'un framework web complet — largement suffisant pour deux endpoints locaux.

```csharp
using System.Net;
using System.Text;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

public class HttpApiServer
{
    private readonly HttpListener _listener = new();

    public HttpApiServer(int port)
    {
        _listener.Prefixes.Add($"http://localhost:{port}/");
    }

    public void Start()
    {
        _listener.Start();
        _ = HandleRequestsAsync();
    }

    public void Stop() => _listener.Stop();

    private async Task HandleRequestsAsync()
    {
        while (_listener.IsListening)
        {
            var context = await _listener.GetContextAsync();
            _ = ProcessRequestAsync(context); // ne bloque pas l'écoute suivante
        }
    }

    private async Task ProcessRequestAsync(HttpListenerContext context)
    {
        var path = context.Request.Url?.AbsolutePath;

        if (path == "/position" && context.Request.HttpMethod == "GET")
        {
            var position = await RunOnMainThreadAsync(GetCurrentPosition);
            await WriteJsonAsync(context, position);
        }
        else if (path == "/teleport" && context.Request.HttpMethod == "POST")
        {
            using var reader = new StreamReader(context.Request.InputStream);
            var body = await reader.ReadToEndAsync();
            var request = JsonSerializer.Deserialize<TeleportRequest>(body);

            await RunOnMainThreadAsync(() => TeleportPlayer(request!));
            await WriteJsonAsync(context, new { success = true });
        }
        else
        {
            context.Response.StatusCode = 404;
            context.Response.Close();
        }
    }

    // Fait le pont entre le thread HTTP et le thread principal du jeu
    private Task<T> RunOnMainThreadAsync<T>(Func<T> fn)
    {
        var tcs = new TaskCompletionSource<T>();
        Server.NextFrame(() => tcs.SetResult(fn()));
        return tcs.Task;
    }

    private Task RunOnMainThreadAsync(Action action)
    {
        var tcs = new TaskCompletionSource<bool>();
        Server.NextFrame(() => { action(); tcs.SetResult(true); });
        return tcs.Task;
    }

    private PositionResponse GetCurrentPosition()
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });
        var pawn = player?.PlayerPawn?.Value;

        if (pawn?.AbsOrigin is null)
            return new PositionResponse { Found = false };

        return new PositionResponse
        {
            Found = true,
            X = pawn.AbsOrigin.X,
            Y = pawn.AbsOrigin.Y,
            Z = pawn.AbsOrigin.Z,
            Pitch = pawn.AbsRotation?.X ?? 0,
            Yaw = pawn.AbsRotation?.Y ?? 0
        };
    }

    private void TeleportPlayer(TeleportRequest request)
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });
        var pawn = player?.PlayerPawn?.Value;

        pawn?.Teleport(
            new Vector(request.X, request.Y, request.Z),
            new QAngle(request.Pitch, request.Yaw, 0)
        );
    }

    private async Task WriteJsonAsync(HttpListenerContext context, object data)
    {
        var json = JsonSerializer.Serialize(data);
        var buffer = Encoding.UTF8.GetBytes(json);
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = buffer.Length;
        await context.Response.OutputStream.WriteAsync(buffer);
        context.Response.Close();
    }
}
```

## Les modèles

```csharp
public class PositionResponse
{
    public bool Found { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Pitch { get; set; }
    public float Yaw { get; set; }
}

public class TeleportRequest
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float Pitch { get; set; }
    public float Yaw { get; set; }
}
```

## Correspondance avec le modèle de données de l'application

`GetCurrentPosition()` renvoie exactement les champs `position` et `viewAngle` d'un `Waypoint` (voir `structure-donnees-lineups.md`) ; `/teleport` consomme ces mêmes champs dans l'autre sens. Aucune conversion supplémentaire n'est nécessaire entre les deux documents.

## Routes de diagnostic ponctuelles

En plus des routes ci-dessus (illustratives — voir le code réel dans `HttpApiServer.cs` pour la version à jour, qui inclut aussi `/capture/prepare`, `/capture/restore`, `/capture/check`, `/grenades/last-detonation` et `/debug/entities`) :

- `/debug/spawns` (GET) énumère les entités `info_player_terrorist`/`info_player_counterterrorist` de la carte chargée — utilisée pour constituer `app/data/seed/spawnpoints.json` (positions de spawn fixes, jamais capturées par l'utilisateur final, voir `structure-donnees-lineups.md`). **Attention** : renvoie un sur-ensemble incluant des spawns d'autres modes (Wingman notamment) — la vraie liste compétitive a dû être confirmée empiriquement (voir `/debug/player_positions` ci-dessous), pas prise telle quelle.
- `/debug/player_positions` (GET) renvoie la position de tous les joueurs valides (bots inclus, contrairement à `GetCurrentPosition` qui ne prend que le premier humain) — a servi à échantillonner sur plusieurs rounds équilibrés (5v5, bots ajoutés via `bot_add_t`/`bot_add_ct`) quels spawns du sur-ensemble ci-dessus sont réellement utilisés en compétitif.
- `/debug/cmd` (POST, `?cmd=...`) exécute une commande console arbitraire côté serveur (`Server.ExecuteCommand`) — a servi à forcer des redémarrages de round (`mp_restartgame 1`) pendant l'échantillonnage. Plus risquée que les autres routes (exécution de commande, pas juste lecture) mais conservée comme outil de diagnostic générique, décision explicite malgré le risque (serveur local uniquement).

Toutes trois laissées en place comme outils de diagnostic réutilisables, pas retirées après usage.

## Suivi des grenades et commandes chat de practice

La logique pure est dans `GrenadeTracker.cs` (sans dépendance CounterStrikeSharp, testée par `plugin/LineupCapturePlugin.Tests`, `dotnet test`) ; `LineupCapturePlugin.RegisterGrenadeEvents()` la branche sur les événements du jeu, en ne tenant compte que du joueur humain :

- **Point d'impact** : `smokegrenade_detonate`, `flashbang_detonate`, `hegrenade_detonate`, `molotov_detonate`, `decoy_started` → `GrenadeTracker.RecordDetonation`, exposé par `GET /grenades/last-detonation` (`{Found, Sequence, GrenadeType, X, Y, Z}`).
- **`.last`** (chat) : `player_jump` + `grenade_thrown` → dernière position au sol avant le lancer (position du saut si le lâcher a lieu en l'air moins de 1,5 s après), angle au lâcher ; téléportation via `PlayerTeleport.SetPosAng` (setpos/setang, comme `/teleport`).
- **Stats sur bot** : `player_blind` (durée de flash) et `player_hurt` (`hegrenade` → message immédiat ; `inferno` → dégâts cumulés, rapportés après 1 s sans dégât ; toute autre arme → arme, partie du corps et dégâts), messages chat au joueur, « mortel » à partir de 100 dégâts. Pour mesurer les vrais dégâts d'un ennemi : friendly fire à 100 % (`server-cfg/gamemode_competitive_server.cfg`), kevlar + casque (`item_assaultsuit`, armure remise à 100 après chaque coup) et PV internes à 10000 (le bot ne meurt jamais, `dmg_health` n'est pas plafonné), appliqués au spawn de chaque bot, à `.botplace` et après chaque dégât.
- **Bots** (chat, choix testé dans `BotRoster.cs`) : `.botplace` déplace le bot le plus éloigné de l'équipe du joueur sur lui ; `.botadd` fait de même avec un bot **pas encore placé** (`bot_add_t`/`bot_add_ct` si aucun n'est libre), pour en poser plusieurs — un bot qui réapparaît redevient libre ; `.botkick` retire le bot le plus proche (`bot_kick "<nom>"`, qui décrémente `bot_quota`) ; `.botclear` les retire tous (`bot_kick`). L'app continue de retirer tous les bots avant une téléportation. Un dégât ou une flash réveille l'IA d'un bot placé, qui tournait alors la tête vers sa visée interne (`Bot.LookYaw`/`LookPitch`, que `setang` ne modifie pas) : la visée est alignée au placement, et après chaque dégât le bot est rendormi, sa visée réalignée et `setang` rejoué (`RestoreBotAngles`). `/debug/player_positions` expose `eyeAngles`, `absRotation`, `vAngle`, `botLook` et `botSleeping` pour ce genre de diagnostic.
- **`.help`** : liste des commandes chat, tenue dans `ChatHelp.Commands` (`BotRoster.cs`).

## Replay d'une séquence par un bot (page Replay)

Enregistrement et rejeu des inputs par CS2-Bot-Controller (voir `installation-locale.md`), piloté par ses commandes exécutées pour le joueur. Notre plugin gère tout le reste ; logique pure testée dans `ReplaySession.cs`, `ReplayInventory.cs`, `ReplayGround.cs` :

- **Session** (`ReplaySession`) : `.rec` bascule l'enregistrement (point de départ, durée, armes et identifiants d'arme du joueur, armes ramassées ou achetées avec leur instant, armes au sol au début et à la fin) ; `.replay` joue une fois, `.replayloop` démarre ou arrête une boucle (`css_replay` ne boucle pas : relancé par un timer).
- **Inventaire du bot** (`ReplayInventory`) : BotController change et lâche les armes **par identifiant d'arme** (`m_iItemDefinitionIndex`), pas par nom, et ne gère pas l'inventaire. Le bot reçoit donc les armes du joueur (noms VData : USP-S et non P2000), et l'identifiant du couteau du joueur est posé sur le sien (couteau à skin non donné, ou couteau de base à défaut). Une arme achetée est donnée un peu avant l'instant enregistré (le changement d'arme n'est tenté qu'au tick où il a eu lieu), après avoir retiré l'arme du même emplacement (sinon elle tombe par terre). L'arme en main n'est pas forcée (`m_hActiveWeapon` écrit à la main : ancien modèle resté affiché) : le replay la sélectionne au premier tick.
- **Sol** (`ReplayGround`) : ramasser avec E échange l'arme en main contre l'arme visée. Au début de chaque replay, le sol est remis comme au début de l'enregistrement : armes lâchées pendant l'enregistrement retirées, armes ramassées recréées à leur place, et le bot les ramasse lui-même (don en secours s'il ne les a pas 0,5 s après). Recréer une arme par `CreateEntityByName` + `DispatchSpawn` **fait planter le serveur** : l'arme est donnée au bot (inventaire vide), rendue active, lâchée (`DropActivePlayerWeapon`), puis placée au tick suivant. Nettoyage avant chaque tour et à la fin : armes recréées et armes lâchées par le bot (`PrevOwner`).
- **Bot rangé** : entre deux replays, le bot n'est pas retiré (le suivant démarre sans attendre ~0,5 s l'arrivée d'un bot) mais vidé de ses armes, endormi, passé dans l'**équipe adverse** (un coéquipier reste toujours au radar, et dézoomait le radar automatique ; un ennemi non repéré, jamais), maintenu à `(0, 0, 12000)` et non transmis au client (`CheckTransmit`, après 0,3 s pour que le client reçoive d'abord son changement d'équipe). Pas sous la carte : le jeu tue ce qui descend trop bas. `MOVETYPE_NONE` n'arrête pas la gravité (le bot retombait sur le toit invisible de la carte, à 352 sur Mirage) et en noclip il s'envolait (input « monter » persistant) : position réappliquée par `pawn.Teleport` à chaque tick où il a bougé (`HoldParkedBot`). Exclu de `.botplace`/`.botadd`/`.botkick` et du wallhack ; remplacé si le joueur a changé d'équipe ou s'il a été retiré. Diagnostic : `/debug/replayground?op=snapshot|spawn|clean|park`.

## Points à valider en développement

- **Nom exact de la propriété d'angle de vue** : cet exemple utilise `AbsRotation`, vu dans un exemple officiel de CounterStrikeSharp pour orienter une téléportation. Pour capturer la direction précise du regard (plutôt que l'orientation du corps), vérifier dans la documentation à jour (`docs.cssharp.dev`) s'il existe une propriété dédiée à la visée de la caméra — les deux ne coïncident pas forcément exactement.
- **Un seul joueur humain supposé** : `GetCurrentPosition`/`TeleportPlayer` prennent le premier joueur non-bot trouvé, cohérent avec un usage solo sur serveur local. À adapter si plusieurs joueurs humains doivent un jour l'utiliser en même temps.
- **Port fixe (5050)** : à rendre configurable si un conflit de port survient sur votre machine.
- **Pas d'authentification** : acceptable puisque le serveur n'écoute que sur `localhost`, donc inaccessible depuis l'extérieur de la machine.
