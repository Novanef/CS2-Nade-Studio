using System.Net;
using System.Text;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using LineupCapturePlugin.Models;

namespace LineupCapturePlugin;

public class HttpApiServer
{
    private readonly HttpListener _listener = new();
    private readonly GrenadeTracker _grenades;
    private readonly AppActionQueue _appActions;
    private readonly Action<AppStatus> _onAppStatus;
    private readonly Action<CCSPlayerController, bool> _setHudVisible;

    // appActions / onAppStatus / setHudVisible : canal du menu radio et du HUD en jeu
    // (LineupCapturePlugin). Les deux callbacks sont appelés sur le thread principal.
    public HttpApiServer(
        int port,
        GrenadeTracker grenades,
        AppActionQueue appActions,
        Action<AppStatus> onAppStatus,
        Action<CCSPlayerController, bool> setHudVisible)
    {
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _grenades = grenades;
        _appActions = appActions;
        _onAppStatus = onAppStatus;
        _setHudVisible = setHudVisible;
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
            HttpListenerContext context;
            try
            {
                // ConfigureAwait(false) partout dans ce fichier : sans ça, la continuation
                // tente de revenir sur le contexte capturé au moment de Load() (thread
                // principal du jeu), ce qui bloque tout le jeu après une certaine mise à
                // jour CS2 — confirmé par isolation en conditions réelles.
                context = await _listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (HttpListenerException)
            {
                break; // listener was stopped
            }
            catch (ObjectDisposedException)
            {
                break;
            }

            _ = ProcessRequestAsync(context); // ne bloque pas l'écoute suivante
        }
    }

    private static readonly TimeSpan MainThreadTimeout = TimeSpan.FromSeconds(5);

    private async Task ProcessRequestAsync(HttpListenerContext context)
    {
        try
        {
            var path = context.Request.Url?.AbsolutePath;

            if (path == "/position" && context.Request.HttpMethod == "GET")
            {
                var position = await RunOnMainThreadAsync(GetCurrentPosition).ConfigureAwait(false);
                await WriteJsonAsync(context, position).ConfigureAwait(false);
            }
            else if (path == "/teleport" && context.Request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<TeleportRequest>(body);

                if (request is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                await RunOnMainThreadAsync(() => TeleportPlayer(request)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = true }).ConfigureAwait(false);
            }
            else if (path == "/teleport/spawn" && context.Request.HttpMethod == "POST")
            {
                // Téléportation vers un spawn (menu radio, page Spawns) avec l'angle
                // d'apparition du jeu, lu sur l'entité de spawn la plus proche ; seuls
                // X/Y/Z de la requête comptent.
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<TeleportRequest>(body);
                if (request is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                var spawnAngle = await RunOnMainThreadAsync(() => TeleportToSpawn(request)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = spawnAngle is not null, spawnAngle = spawnAngle ?? false }).ConfigureAwait(false);
            }
            else if (path == "/equip" && context.Request.HttpMethod == "POST")
            {
                // Grenade du lineup en main après une téléportation (donnée au joueur
                // s'il ne l'a pas).
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<EquipRequest>(body);
                if (request is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                var equipped = await EquipGrenadeAsync(request.Grenade, request.Side).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = equipped }).ConfigureAwait(false);
            }
            else if (path == "/capture/prepare" && context.Request.HttpMethod == "POST")
            {
                var original = await RunOnMainThreadAsync(PrepareCapture).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = true, original }).ConfigureAwait(false);
            }
            else if (path == "/capture/restore" && context.Request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<RestoreHudRequest>(body);

                if (request?.Original is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                await RunOnMainThreadAsync(() => RestoreCapture(request.Original)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = true }).ConfigureAwait(false);
            }
            else if (path == "/menu/actions" && context.Request.HttpMethod == "GET")
            {
                // Sondé par l'app (~150 ms) : actions du menu radio qui la concernent
                // (capture, test, lineups…), après le numéro `after` déjà traité. File
                // thread-safe, pas d'entité lue : pas besoin du thread principal.
                long.TryParse(context.Request.QueryString["after"], out var after);
                _appActions.MarkPolled(AppActionQueue.NowSeconds());
                var actions = _appActions.Since(after).Select(a => new { seq = a.Seq, action = a.Action });
                await WriteJsonAsync(context, new { last = _appActions.Last, actions }).ConfigureAwait(false);
            }
            else if (path == "/hud/status" && context.Request.HttpMethod == "POST")
            {
                using var reader = new StreamReader(context.Request.InputStream);
                var body = await reader.ReadToEndAsync().ConfigureAwait(false);
                var request = JsonSerializer.Deserialize<HudStatusRequest>(body);
                if (request is null)
                {
                    context.Response.StatusCode = 400;
                    context.Response.Close();
                    return;
                }

                var status = new AppStatus(request.State, request.Message, request.Lineup, request.LineupDetail, request.Grenade);
                await RunOnMainThreadAsync(() => _onAppStatus(status)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { success = true }).ConfigureAwait(false);
            }
            else if (path == "/status" && context.Request.HttpMethod == "GET")
            {
                // Utilisé avant une téléportation vers un spawn : vérifie que le
                // serveur a bien chargé la carte attendue avant d'envoyer des
                // coordonnées qui n'ont de sens que sur cette carte précise.
                var mapName = await RunOnMainThreadAsync(() => Server.MapName).ConfigureAwait(false);
                await WriteJsonAsync(context, new { mapName }).ConfigureAwait(false);
            }
            else if (path == "/grenades/last-detonation" && context.Request.HttpMethod == "GET")
            {
                // Sondé par l'app pour enregistrer le point d'impact d'un lineup (voir
                // app/core/impact.py). L'état est écrit par les handlers d'événements du
                // jeu (thread principal) : lu là aussi, jamais depuis le thread HTTP.
                var detonation = await RunOnMainThreadAsync(GetLastDetonation).ConfigureAwait(false);
                await WriteJsonAsync(context, detonation).ConfigureAwait(false);
            }
            else if (path == "/debug/entities" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic temporaire — liste toutes les entités dont le nom de
                // classe (DesignerName) contient un des mots-clés donnés en query
                // string (?contains=smoke,fire,particle), pour identifier les
                // vraies entités derrière la fumée/le feu persistants.
                var keywords = (context.Request.QueryString["contains"] ?? "smoke,fire,particle,inferno")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var names = await RunOnMainThreadAsync(() => ListEntityDesignerNames(keywords)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { names }).ConfigureAwait(false);
            }
            else if (path == "/debug/spawns" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic — énumère les entités de spawn (info_player_terrorist /
                // info_player_counterterrorist) de la carte actuellement chargée, pour
                // constituer une bonne fois pour toutes les données de spawn par carte
                // (statiques, jamais capturées par l'utilisateur final — voir
                // docs/structure-donnees-lineups.md, section "Lineups instantanés").
                var spawns = await RunOnMainThreadAsync(ListSpawnEntities).ConfigureAwait(false);
                await WriteJsonAsync(context, new { mapName = Server.MapName, spawns }).ConfigureAwait(false);
            }
            else if (path == "/debug/player_positions" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic ponctuel — positions de TOUS les joueurs valides (bots
                // inclus, contrairement à GetCurrentPosition qui exclut les bots),
                // pour échantillonner empiriquement les spawns réellement utilisés
                // en mode compétitif sur plusieurs rounds (voir ListSpawnEntities,
                // qui renvoie un sur-ensemble incluant potentiellement des spawns
                // d'autres modes).
                var positions = await RunOnMainThreadAsync(ListPlayerPositions).ConfigureAwait(false);
                await WriteJsonAsync(context, new { positions }).ConfigureAwait(false);
            }
            else if (path == "/debug/cmd" && context.Request.HttpMethod == "POST")
            {
                // Diagnostic ponctuel — exécute une commande console arbitraire côté
                // serveur (ex. ent_dump) pour investiguer des propriétés d'entité non
                // exposées par l'API C#. Sortie visible dans la console/le log du
                // serveur, pas dans la réponse HTTP (Server.ExecuteCommand n'a pas de
                // valeur de retour) — à retirer une fois l'investigation terminée.
                var cmd = context.Request.QueryString["cmd"] ?? "";
                await RunOnMainThreadAsync(() => Server.ExecuteCommand(cmd)).ConfigureAwait(false);
                await WriteJsonAsync(context, new { executed = cmd }).ConfigureAwait(false);
            }
            else if (path == "/debug/clientcmd" && context.Request.HttpMethod == "POST")
            {
                // Diagnostic — commande exécutée pour le joueur humain : mode=client
                // (ExecuteClientCommand, envoyée à sa console) ou server
                // (ExecuteClientCommandFromServer, comme s'il l'envoyait au serveur).
                var cmd = context.Request.QueryString["cmd"] ?? "";
                var mode = context.Request.QueryString["mode"] ?? "client";
                await RunOnMainThreadAsync(() =>
                {
                    var player = Utilities.GetPlayers().FirstOrDefault(p => p is { IsValid: true, IsBot: false });
                    if (player is null) return;
                    if (mode == "server") player.ExecuteClientCommandFromServer(cmd);
                    else player.ExecuteClientCommand(cmd);
                }).ConfigureAwait(false);
                await WriteJsonAsync(context, new { executed = cmd, mode }).ConfigureAwait(false);
            }
            else if (path == "/debug/wallhack" && context.Request.HttpMethod == "GET")
            {
                var state = await RunOnMainThreadAsync(() => Wallhack.Current?.Describe()).ConfigureAwait(false);
                await WriteJsonAsync(context, state ?? new { enabled = false }).ConfigureAwait(false);
            }
            else if (path == "/debug/replayground" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic du sol du replay : ?op=snapshot (armes au sol), ?op=spawn&name=
                // weapon_ak47&x=&y=&z= (recrée une arme comme au replay), ?op=clean.
                var q = context.Request.QueryString;
                var result = await RunOnMainThreadAsync(() =>
                    LineupCapturePlugin.Instance?.DebugReplayGround(q["op"] ?? "snapshot", q["name"],
                        float.TryParse(q["x"], System.Globalization.CultureInfo.InvariantCulture, out var x) ? x : 0,
                        float.TryParse(q["y"], System.Globalization.CultureInfo.InvariantCulture, out var y) ? y : 0,
                        float.TryParse(q["z"], System.Globalization.CultureInfo.InvariantCulture, out var z) ? z : 0)).ConfigureAwait(false);
                await WriteJsonAsync(context, result ?? new { error = "plugin absent" }).ConfigureAwait(false);
            }
            else if (path == "/debug/weapons" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic — arme active et armes portées par le joueur humain (ou par le
                // joueur/bot du slot ?slot=N) : classname, nom d'origine (VData), identifiant.
                int? slot = int.TryParse(context.Request.QueryString["slot"], out var s) ? s : null;
                var weapons = await RunOnMainThreadAsync(() =>
                {
                    var player = slot is { } n
                        ? Utilities.GetPlayerFromSlot(n)
                        : Utilities.GetPlayers().FirstOrDefault(p => p is { IsValid: true, IsBot: false });
                    var services = player is { IsValid: true } ? player.PlayerPawn?.Value?.WeaponServices : null;
                    object? Describe(CBasePlayerWeapon? w) => w is not { IsValid: true } ? null : new
                    {
                        designer = w.DesignerName,
                        vdata = w.GetVData<CCSWeaponBaseVData>()?.Name,
                        defIndex = w.AttributeManager.Item.ItemDefinitionIndex,
                    };
                    return new
                    {
                        name = player?.PlayerName,
                        active = Describe(services?.ActiveWeapon.Value),
                        owned = services?.MyWeapons.Select(h => Describe(h.Value)).ToList(),
                    };
                }).ConfigureAwait(false);
                await WriteJsonAsync(context, weapons).ConfigureAwait(false);
            }
            else if (path == "/capture/check" && context.Request.HttpMethod == "GET")
            {
                // Diagnostic uniquement — lecture pure de HideHUD côté serveur, pour
                // vérifier s'il reste stable dans le temps ou s'il est réinitialisé
                // (ex. par un cycle d'échauffement qui recrée le pawn du joueur).
                var current = await RunOnMainThreadAsync(GetCurrentHideHud).ConfigureAwait(false);
                await WriteJsonAsync(context, new { current }).ConfigureAwait(false);
            }
            else
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[LineupCapturePlugin] Erreur sur {context.Request.Url}: {ex}");
            try
            {
                context.Response.StatusCode = 500;
                context.Response.Close();
            }
            catch
            {
                // la réponse a peut-être déjà été fermée/envoyée
            }
        }
    }

    // Fait le pont entre le thread HTTP et le thread principal du jeu.
    // Un timeout évite qu'une requête reste bloquée indéfiniment si le
    // callback ne s'exécute jamais (ex. serveur pas encore en train de tick).
    private async Task<T> RunOnMainThreadAsync<T>(Func<T> fn)
    {
        var tcs = new TaskCompletionSource<T>();
        Server.NextFrame(() =>
        {
            try
            {
                tcs.TrySetResult(fn());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(MainThreadTimeout)).ConfigureAwait(false);
        if (completed != tcs.Task)
            throw new TimeoutException("Le serveur n'a pas répondu à temps (thread principal non disponible).");

        return await tcs.Task.ConfigureAwait(false);
    }

    private async Task RunOnMainThreadAsync(Action action)
    {
        var tcs = new TaskCompletionSource<bool>();
        Server.NextFrame(() =>
        {
            try
            {
                action();
                tcs.TrySetResult(true);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(MainThreadTimeout)).ConfigureAwait(false);
        if (completed != tcs.Task)
            throw new TimeoutException("Le serveur n'a pas répondu à temps (thread principal non disponible).");

        await tcs.Task.ConfigureAwait(false);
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
            // EyeAngles est l'angle de visée réel (yeux/caméra) ; AbsRotation ne reflète que
            // l'orientation du corps (le pitch y reste à 0 quel que soit le regard vertical).
            Pitch = pawn.EyeAngles?.X ?? 0,
            Yaw = pawn.EyeAngles?.Y ?? 0
        };
    }

    private void TeleportPlayer(TeleportRequest request)
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });

        if (player?.PlayerPawn?.Value is null)
            return;

        // Voir PlayerTeleport.SetPosAng pour pourquoi setpos/setang plutôt que Teleport().
        PlayerTeleport.SetPosAng(player, request.X, request.Y, request.Z, request.Pitch, request.Yaw);
    }

    // Le serveur ne peut pas choisir l'arme du joueur par `use weapon_xxx` (sans effet,
    // qu'elle passe par ExecuteClientCommand ou ExecuteClientCommandFromServer), et forcer
    // m_hActiveWeapon côté serveur affiche la grenade avec un bug visuel. `slotN` envoyé à
    // la console du joueur (ExecuteClientCommand) marche, et `slot4` fait défiler les
    // grenades portées : on l'envoie jusqu'à tomber sur la bonne (testé en jeu).
    private const int MaxGrenadeCycles = 6;
    private const int GrenadeCycleDelayMs = 200;

    private async Task<bool> EquipGrenadeAsync(string grenade, string? side)
    {
        var wanted = await RunOnMainThreadAsync(() => GiveGrenadeIfMissing(grenade, side)).ConfigureAwait(false);
        if (wanted is null)
            return false;

        for (var attempt = 0; attempt <= MaxGrenadeCycles; attempt++)
        {
            var holding = await RunOnMainThreadAsync(() =>
            {
                var player = HumanPlayer();
                var active = player?.PlayerPawn?.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName;
                if (active == wanted)
                    return true;
                if (attempt < MaxGrenadeCycles)
                    player?.ExecuteClientCommand("slot4");
                return false;
            }).ConfigureAwait(false);
            if (holding)
                return true;
            await Task.Delay(GrenadeCycleDelayMs).ConfigureAwait(false);
        }
        return false;
    }

    // Nom de l'arme à mettre en main, donnée au joueur s'il ne l'a pas (voir
    // GrenadeWeapon.PlanEquip) ; null sans joueur vivant ou pour un type inconnu.
    private static string? GiveGrenadeIfMissing(string grenade, string? side)
    {
        var player = HumanPlayer();
        var pawn = player?.PlayerPawn?.Value;
        if (player is null || pawn is null || !pawn.IsValid || pawn.LifeState != (byte)LifeState_t.LIFE_ALIVE)
            return null;

        var isCt = side is null ? player.Team == CsTeam.CounterTerrorist : side == "CT";
        var wanted = GrenadeWeapon.DesignerName(grenade, isCt);
        if (wanted is null)
            return null;

        var owned = pawn.WeaponServices?.MyWeapons
            .Select(handle => handle.Value?.DesignerName)
            .OfType<string>() ?? Enumerable.Empty<string>();
        var plan = GrenadeWeapon.PlanEquip(owned, wanted);
        if (plan.Remove is not null)
        {
            // Donnée au tick suivant : dans le même tick, le jeu compte encore la grenade
            // retirée et refuse la deuxième grenade de feu (constaté en jeu).
            player.RemoveItemByDesignerName(plan.Remove);
            Server.NextFrame(() =>
            {
                if (player.IsValid)
                    player.GiveNamedItem(wanted);
            });
        }
        else if (plan.Give)
        {
            player.GiveNamedItem(wanted);
        }
        return wanted;
    }

    private static CCSPlayerController? HumanPlayer() =>
        Utilities.GetPlayers().FirstOrDefault(p => p is { IsValid: true, IsBot: false });

    // null : aucun joueur ; true : angle d'apparition trouvé ; false : aucune entité de spawn
    // assez proche, téléporté en gardant l'angle de vue actuel.
    private bool? TeleportToSpawn(TeleportRequest request)
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });
        var pawn = player?.PlayerPawn?.Value;
        if (player is null || pawn?.EyeAngles is null)
            return null;

        var spawns = new List<SpawnInfo>();
        foreach (var entity in Utilities.GetAllEntities())
        {
            if (entity.DesignerName != "info_player_terrorist" && entity.DesignerName != "info_player_counterterrorist")
                continue;
            var spawnEntity = entity.As<CBaseEntity>();
            if (spawnEntity?.AbsOrigin is null || spawnEntity.AbsRotation is null)
                continue;
            spawns.Add(new SpawnInfo(
                new Vec3(spawnEntity.AbsOrigin.X, spawnEntity.AbsOrigin.Y, spawnEntity.AbsOrigin.Z),
                spawnEntity.AbsRotation.Y));
        }

        var spawn = SpawnLocator.Nearest(spawns, new Vec3(request.X, request.Y, request.Z));
        var pitch = spawn is null ? pawn.EyeAngles.X : 0f;
        var yaw = spawn?.Yaw ?? pawn.EyeAngles.Y;
        PlayerTeleport.SetPosAng(player, request.X, request.Y, request.Z, pitch, yaw);
        return spawn is not null;
    }

    private DetonationResponse GetLastDetonation()
    {
        var last = _grenades.LastDetonation;
        if (last is null)
            return new DetonationResponse { Found = false };

        return new DetonationResponse
        {
            Found = true,
            Sequence = last.Sequence,
            GrenadeType = last.GrenadeType,
            X = last.Position.X,
            Y = last.Position.Y,
            Z = last.Position.Z,
        };
    }

    // HIDEHUD_ALL (bit 1<<2) — masque l'ensemble du HUD (santé, argent, armes, radar,
    // scoreboard...). Contrairement aux convars cl_* (cosmétiques, jamais répliquées
    // au serveur — confirmé non fonctionnel via ExecuteClientCommandFromServer et via
    // une entité point_clientcommand, deux tentatives sans effet), `HideHUD` est un
    // champ d'entité RÉSEAUTÉ et server-authoritative sur CCSPlayerPawn (même famille
    // que AbsOrigin/EyeAngles, déjà lus avec succès) — c'est le mécanisme utilisé par
    // le jeu lui-même pendant la cinématique d'intro d'un match compétitif. Le viseur
    // est masqué aussi (dessiné côté app à la place, voir app/core/capture.py — il est
    // toujours au centre exact de l'écran).
    private const uint HideHudAll = 0xFFFF;

    // La pièce manquante dans toutes les tentatives précédentes (convars cl_*,
    // entité point_clientcommand, événement GameEvent synthétique, ReplicateConVar
    // seul) : modifier `pawn.HideHUD` via le setter C# change la mémoire côté
    // SERVEUR (d'où la lecture cohérente via /capture/check) mais ne force pas le
    // moteur Source 2 à renvoyer cette valeur au client — sans marquer le champ
    // comme modifié, il n'est simplement jamais réseauté. `Utilities.SetStateChanged`
    // force cette propagation. Money masqué en complément via `ReplicateConVar`
    // (convar serveur légitime, pas cosmétique — voir plus haut pour la distinction).
    //
    // sv_grenade_trajectory (ligne de trajectoire), sv_grenade_trajectory_prac_pipreview
    // (caméra qui suit la grenade), sv_grenade_trajectory_prac_trailtime (durée
    // d'affichage du tracé après impact) et sv_showimpacts (marqueurs d'impact) sont
    // de vraies convars SERVEUR (sv_cheats), répliquées normalement à tous les
    // clients par le moteur — pas besoin des contournements ci-dessus (propres aux
    // convars cosmétiques cl_*/champs d'entité). Lues/écrites via `StringValue`
    // plutôt que `GetPrimitiveValue<bool>()`/`SetValue(bool)` : ce dernier a échoué
    // silencieusement pour sv_grenade_trajectory_prac_pipreview en conditions
    // réelles (restauration à la mauvaise valeur), probablement un type interne qui
    // n'est pas un vrai bool — StringValue fonctionne quel que soit le type réel.
    // "sv_grenade_trajectory" n'existe pas sur ce build CS2 (confirmé en jeu — la
    // console répond "n'existe pas") malgré plusieurs sources en ligne qui la
    // mentionnent ; ConVar.Find la retourne silencieusement à null et l'ignore, sans
    // effet ni erreur. Le masquage de la trajectoire repose donc entièrement sur
    // sv_grenade_trajectory_prac_pipreview (caméra) et _prac_trailtime (durée
    // d'affichage du tracé, mis à 0 — à valider en jeu si ça suffit à cacher la ligne).
    private static readonly string[] HideConVarNames =
    {
        "sv_grenade_trajectory_prac_pipreview",
        "sv_grenade_trajectory_prac_trailtime",
        "sv_showimpacts",
    };

    private CaptureState? PrepareCapture()
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });
        var pawn = player?.PlayerPawn?.Value;

        if (player is null || pawn is null)
            return null;

        var conVarOriginals = new Dictionary<string, string>();
        foreach (var name in HideConVarNames)
        {
            var conVar = ConVar.Find(name);
            if (conVar is null)
                continue;
            conVarOriginals[name] = conVar.StringValue;
            conVar.StringValue = "0";
        }

        var original = new CaptureState { HideHud = pawn.HideHUD, ConVars = conVarOriginals };

        pawn.HideHUD = HideHudAll;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_iHideHUD");
        player.ReplicateConVar("mp_maxmoney", "0");
        LineupCapturePlugin.HideEffectsForCapture = true;
        // Notre HUD (custom_hud_layout) n'est pas concerné par m_iHideHUD.
        _setHudVisible(player, false);

        return original;
    }

    private void RestoreCapture(CaptureState original)
    {
        var player = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false });
        var pawn = player?.PlayerPawn?.Value;

        if (player is null || pawn is null)
            return;

        pawn.HideHUD = original.HideHud;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_iHideHUD");

        if (original.ConVars is not null)
        {
            foreach (var (name, value) in original.ConVars)
            {
                var conVar = ConVar.Find(name);
                if (conVar is not null)
                    conVar.StringValue = value;
            }
        }

        var maxMoney = ConVar.Find("mp_maxmoney")?.GetPrimitiveValue<int>() ?? 16000;
        player.ReplicateConVar("mp_maxmoney", maxMoney.ToString());
        LineupCapturePlugin.HideEffectsForCapture = false;
        _setHudVisible(player, true);
    }

    private List<string> ListEntityDesignerNames(string[] keywords)
    {
        var counts = new Dictionary<string, int>();
        foreach (var entity in Utilities.GetAllEntities())
        {
            var name = entity.DesignerName;
            if (string.IsNullOrEmpty(name))
                continue;
            if (!keywords.Any(k => name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                continue;
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }
        return counts.Select(kv => $"{kv.Key} x{kv.Value}").OrderBy(s => s).ToList();
    }

    private List<object> ListSpawnEntities()
    {
        var result = new List<object>();
        foreach (var entity in Utilities.GetAllEntities())
        {
            if (entity.DesignerName != "info_player_terrorist" && entity.DesignerName != "info_player_counterterrorist")
                continue;

            var origin = entity.As<CBaseEntity>()?.AbsOrigin;
            if (origin is null)
                continue;

            result.Add(new
            {
                side = entity.DesignerName == "info_player_terrorist" ? "T" : "CT",
                x = origin.X,
                y = origin.Y,
                z = origin.Z,
            });
        }
        return result;
    }

    private List<object> ListPlayerPositions()
    {
        var result = new List<object>();
        foreach (var player in Utilities.GetPlayers())
        {
            if (player is not { IsValid: true })
                continue;

            var pawn = player.PlayerPawn?.Value;
            if (pawn?.AbsOrigin is null)
                continue;

            result.Add(new
            {
                name = player.PlayerName,
                team = player.TeamNum,
                isBot = player.IsBot,
                x = pawn.AbsOrigin.X,
                y = pawn.AbsOrigin.Y,
                z = pawn.AbsOrigin.Z,
                // Diagnostic de la rotation d'un bot figé quand il est touché : quel angle
                // bouge (yeux, corps, v_angle, visée de l'IA) ?
                eyeAngles = Angles(pawn.EyeAngles),
                absRotation = Angles(pawn.AbsRotation),
                vAngle = Angles(pawn.V_angle),
                botLook = pawn.Bot is { } bot ? new[] { bot.LookPitch, bot.LookYaw } : null,
                botSleeping = pawn.Bot?.IsSleeping,
                // Diagnostic du noclip et du gel des bots (m_MoveType / m_nActualMoveType).
                moveType = pawn.MoveType.ToString(),
                actualMoveType = pawn.ActualMoveType.ToString(),
            });
        }
        return result;
    }

    private static float[]? Angles(QAngle? a) => a is null ? null : new[] { a.X, a.Y, a.Z };

    private uint? GetCurrentHideHud()
    {
        var pawn = Utilities.GetPlayers()
            .FirstOrDefault(p => p is { IsValid: true, IsBot: false })?.PlayerPawn?.Value;

        return pawn?.HideHUD;
    }

    private async Task WriteJsonAsync(HttpListenerContext context, object data)
    {
        var json = JsonSerializer.Serialize(data);
        var buffer = Encoding.UTF8.GetBytes(json);
        context.Response.ContentType = "application/json";
        context.Response.ContentLength64 = buffer.Length;
        await context.Response.OutputStream.WriteAsync(buffer).ConfigureAwait(false);
        context.Response.Close();
    }
}
