using System;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;

namespace LineupCapturePlugin;

public class LineupCapturePlugin : BasePlugin
{
    public override string ModuleName => "Lineup Capture API";
    public override string ModuleVersion => "0.1.0";

    private HttpApiServer? _server;

    // Point d'impact (lu par l'app via /grenades/last-detonation), position de `.last`
    // et cumul des dégâts de feu sur bot — logique pure dans GrenadeTracker.cs,
    // alimentée par les handlers d'événements de RegisterGrenadeEvents().
    private readonly GrenadeTracker _grenades = new();
    private readonly FlightTimer _flights = new();
    private readonly Wallhack _wallhack = new();
    private readonly ReplaySession _replay = new();
    private CounterStrikeSharp.API.Modules.Timers.Timer? _replayTimer;
    // Incrémenté à chaque replay/arrêt : les dons d'armes programmés d'un replay
    // précédent (ramassages) ne s'appliquent plus.
    private int _replayGeneration;
    private readonly FireDamageAggregator _fireDamage = new();
    private readonly Dictionary<int, string> _fireVictimNames = new();

    // Bots déjà placés (.botplace/.botadd), que .botadd ne reprend pas — BotRoster.cs.
    private readonly BotRoster _bots = new();

    // HUD en jeu (HudLayout.cs) et menu radio paginé (RadioMenu.cs) qu'il affiche.
    private readonly HudLayout _hud = new();
    private readonly RadioMenu _menu = new();
    private string _hudStatus = "";
    private string _hudStatusClass = "";

    // Canal avec l'app (HttpApiServer) : actions du menu qu'elle exécute (capture, test,
    // lineups…) et lineup en cours qu'elle signale pour le HUD.
    private readonly AppActionQueue _appActions = new();
    private string _hudLineup = "";
    private string _hudLineupDetail = "";
    private string _hudLineupGrenade = "";

    // PV internes des bots : très au-dessus de tout dégât possible en un coup, pour que
    // le moteur calcule et rapporte les vrais dégâts (pas plafonnés aux PV restants) et
    // que le bot ne meure jamais. Le message indique « mortel » à partir de 100 dégâts,
    // les PV d'un vrai ennemi (voir BotStatsMessages.EnemyHealth).
    private const int BotHealth = 10000;

    // Espace initial : sans lui, CS2 ignore la première couleur d'un message chat.
    private static readonly string ChatPrefix = $" {ChatColors.Green}[Nade Studio]{ChatColors.Default} ";

    // Arme/grenade en magenta, valeurs (dégâts, durée) en bleu clair, partie du corps en
    // violet clair, nom du bot en vert citron, « mortel » en rouge. Aucun ton jaune/orange
    // (Gold, Orange, Yellow, Olive) : illisible sur les cartes aux couleurs sable.
    private static readonly ChatStyle Chat = new(
        Default: ChatColors.Default.ToString(),
        Label: ChatColors.Magenta.ToString(),
        Value: ChatColors.LightBlue.ToString(),
        Part: ChatColors.LightPurple.ToString(),
        Name: ChatColors.Lime.ToString(),
        Lethal: ChatColors.Red.ToString());

    // Vu par HttpApiServer (PrepareCapture) pour activer/désactiver la suppression
    // des grenades/fumée/feu pendant une capture — voir Load() ci-dessous. Masquer
    // uniquement la transmission (comme pour prop_door_rotating dans le TestPlugin
    // officiel CounterStrikeSharp) suffit pour un projectile encore en vol (mise à
    // jour réseau continue), mais PAS pour le nuage de fumée ou le feu une fois
    // détonés : ce sont des effets particules déclenchés une fois côté client (joués
    // localement dès réception de l'événement de détonation), et couper leur
    // transmission après coup ne les arrête pas rétroactivement (confirmé en
    // conditions réelles). Solution retenue pour tout, par simplicité et fiabilité :
    // suppression directe (`.Remove()`) de ces entités, en continu à chaque tick
    // tant que la capture est en cours (pas un seul passage — le feu d'un molotov
    // continue de faire apparaître de nouveaux segments `inferno` pendant qu'il se
    // propage). Pas de restauration possible ni cherchée (un screenshot n'a pas
    // besoin que ces objets continuent d'exister après coup).
    public static bool HideEffectsForCapture = false;

    private static readonly string[] EffectDesignerNames =
    {
        "smokegrenade_projectile",
        "hegrenade_projectile",
        "flashbang_projectile",
        "decoy_projectile",
        "molotov_projectile",
        "inferno", // logique/dégâts du feu des incendiaires/molotov — seule entité feu confirmée (pas _firesmoke)
        "_firesmoke", // gardé par précaution, aucun effet constaté sur ce build
        "info_particle_system", // gardé par précaution, aucun effet constaté sur ce build
    };

    internal static LineupCapturePlugin? Instance { get; private set; }

    public override void Load(bool hotReload)
    {
        Instance = this;
        StartHttpApi();

        RegisterGrenadeEvents();

        // Le moteur remet TOUS les convars serveur à leurs valeurs par défaut à la
        // déconnexion du dernier joueur humain (ResetGameConVarsToDefaults, vu dans les
        // logs du jeu), ce qui efface sv_cheats, munitions/grenades illimitées, régén,
        // etc. — pas seulement au lancement du serveur comme documenté initialement (voir
        // CLAUDE.md). Rien ne permet d'empêcher ce reset côté convars (sv_hibernate_when_empty
        // lui-même est remis à sa valeur par défaut par ce même mécanisme). La seule option
        // fiable est de réappliquer toute la config practice à la reconnexion, exactement
        // comme au démarrage du serveur — d'où le exec ici du même fichier hook plutôt que
        // de dupliquer sa liste de convars en C#.
        RegisterEventHandler<EventPlayerConnectFull>((@event, info) =>
        {
            var player = @event.Userid;
            if (player != null && !player.IsBot)
            {
                Server.ExecuteCommand("exec gamemode_competitive_server.cfg");
                // Menu radio forcément fermé à la connexion : le HUD invite à l'ouvrir.
                _menu.MarkClosed();
                // Rappel en chat, en plus du HUD. Différé : à la connexion, le chat du
                // client n'est pas encore prêt et les messages seraient perdus.
                AddTimer(5f, () =>
                {
                    if (!player.IsValid)
                        return;
                    foreach (var line in ChatText.OpenRadioMenuReminder(Chat))
                        player.PrintToChat(" " + line);
                });
            }
            return HookResult.Continue;
        });

        RegisterListener<Listeners.CheckTransmit>((CCheckTransmitInfoList infoList) =>
        {
            // Bot de replay rangé : son pawn n'est pas envoyé au client (ni modèle, ni
            // position, ni point au radar) ; son contrôleur oui (tableau des scores). Retirer
            // un pawn de joueur de la transmission est réputé pouvoir faire planter le client :
            // à surveiller (demandé pour le vérifier en conditions réelles).
            if (_replay.BotSlot is { } parkedSlot && _replay.HidesFromClient(parkedSlot, Server.CurrentTime)
                && Utilities.GetPlayerFromSlot(parkedSlot)?.PlayerPawn.Value is { IsValid: true } parkedPawn)
                foreach (var (info, _) in infoList)
                    info.TransmitEntities.Remove(parkedPawn.Index);

            if (HideEffectsForCapture)
            {
                RemoveAllGrenadeEffects();
                // Contours du wallhack absents des screenshots : non transmis au client
                // pendant la capture, de retour dès la fin (rien à restaurer).
                foreach (var (info, _) in infoList)
                    foreach (var index in _wallhack.EntityIndexes())
                        info.TransmitEntities.Remove(index);
            }
        });

        // EventPlayerChat (game event "player_chat") est un événement "après coup" : il
        // se déclenche une fois le message déjà diffusé à tous les clients, donc
        // HookResult.Handled dessus ne supprime rien (confirmé par un rapport de bug
        // CounterStrikeSharp — le message reste visible même en renvoyant Handled).
        // AddCommandListener sur "say"/"say_team" en revanche s'exécute AVANT que le
        // moteur ne traite/diffuse la commande : HookResult.Handled y bloque réellement
        // la commande, donc c'est le seul point d'accroche qui permette d'intercepter et
        // de masquer ".rethrow".
        AddCommandListener("say", OnSayCommand);
        AddCommandListener("say_team", OnSayCommand);

        RegisterHud();
        RegisterInfiniteMoney();
        RegisterListener<Listeners.OnTick>(HoldParkedBot);
        AddTimer(0.2f, WatchToggles, CounterStrikeSharp.API.Modules.Timers.TimerFlags.REPEAT);
    }

    // Port 5050 encore pris (ex. ancien serveur en cours d'arrêt au redémarrage) : sans
    // ce rattrapage, l'exception de HttpListener.Start() faisait échouer tout Load() —
    // commandes chat, HUD et bots compris, pas seulement l'API. On réessaie toutes les
    // 5 s avec un nouvel HttpListener (celui dont Start() a échoué n'est plus utilisable).
    private void StartHttpApi()
    {
        try
        {
            var server = new HttpApiServer(port: 5050, _grenades, _appActions, OnAppStatus, (player, visible) => _hud.SetVisible(player, visible));
            server.Start();
            _server = server;
            Console.WriteLine("[LineupCapturePlugin] API HTTP démarrée sur le port 5050");
        }
        catch (System.Net.HttpListenerException ex)
        {
            Console.WriteLine($"[LineupCapturePlugin] API HTTP indisponible ({ex.Message}) — nouvel essai dans 5 s");
            AddTimer(5f, StartHttpApi);
        }
    }

    private void RegisterHud()
    {
        // Nouvelle carte : le menu repart de l'accueil.
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _menu.Reset();
            _hudStatus = "";
            _flights.Clear();
            _wallhack.Forget();
            _replayTimer?.Kill();
            _replayTimer = null;
            _replay.Reset();
            _restoredWeapons.Clear();
        });
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            _hud.EnsureSpawned();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerSpawn>((e, _) =>
        {
            var player = e.Userid;
            if (!IsHuman(player))
                return HookResult.Continue;
            // Renvoyé après coup : le client n'a peut-être pas encore chargé la mise en page.
            AddTimer(0.5f, () => RefreshHud(player!));
            AddTimer(2.5f, () => RefreshHud(player!));
            return HookResult.Continue;
        });
    }

    // Renvoie tout l'état du HUD (carte, état, stats, page du menu) au joueur. Appelé
    // après chaque action plutôt que de suivre ce qui a déjà été envoyé : l'état envoyé
    // avant que le client ait chargé la mise en page est perdu (voir HudLayout).
    private void RefreshHud(CCSPlayerController player)
    {
        if (!player.IsValid)
            return;
        var last = _grenades.LastDetonation;
        _menu.Toggles = CurrentToggles(player);
        _hud.Show(player, new HudState(
            Map: Server.MapName,
            Status: _hudStatus,
            StatusClass: _hudStatusClass,
            Lineup: _hudLineup,
            LineupDetail: _hudLineupDetail,
            LineupGrenade: _hudLineupGrenade,
            Bots: AliveBots().Count(b => _bots.PlacedAngles(b.Slot) is not null).ToString(),
            // Icône de la grenade ; tiret tant qu'aucun lancer n'est enregistré.
            LastThrow: last is null ? "—" : "",
            LastThrowGrenade: last?.GrenadeType ?? "",
            MenuTitle: _menu.Title,
            MenuEntries: _menu.Entries,
            MenuOpen: _menu.IsOpen));
    }

    private HookResult OnSayCommand(CCSPlayerController? player, CommandInfo info)
    {
        var text = ChatText.FromSayArgs(info.ArgString);
        if (player == null || !player.IsValid || player.IsBot)
            return HookResult.Continue;


        // Touches 5-9 du menu radio (`.r5`…`.r9`) : action selon la page courante.
        if (RadioMenu.ParseKey(text) is { } key)
        {
            OnRadioKey(player, key);
            return HookResult.Handled;
        }

        var result = RunChatCommand(player, text);
        if (result == HookResult.Handled)
            RefreshHudSoon(player);
        return result;
    }

    // Un bot ajouté par bot_add_* n'est placé qu'après ~0,5 s (PlaceBotOnPlayer) : le
    // rafraîchissement immédiat ne le compterait pas encore.
    // POST /hud/status (thread principal) : l'état de l'app remplace la ligne d'état et le
    // lineup affichés par le HUD.
    private void OnAppStatus(AppStatus status)
    {
        _hudStatus = status.Message;
        _hudStatusClass = AppStatus.StatusClass(status.State);
        _hudLineup = status.Lineup;
        _hudLineupDetail = status.LineupDetail;
        _hudLineupGrenade = status.Grenade;
        var human = Utilities.GetPlayers().FirstOrDefault(IsHuman);
        if (human is not null)
            RefreshHud(human);
    }

    // État réel des bascules du menu, relu à chaque affichage (noclip : qu'il ait été changé
    // par le menu, la console ou une mort). La commande noclip ne change que
    // m_nActualMoveType : m_MoveType reste à WALK (vérifié en jeu).
    private MenuToggles CurrentToggles(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        return new MenuToggles(
            Wallhack: _wallhack.Enabled,
            Recording: _replay.Recording,
            ReplayLoop: _replay.Looping,
            Noclip: pawn?.ActualMoveType == MoveType_t.MOVETYPE_NOCLIP);
    }

    // Le HUD n'est rafraîchi qu'après une action : une bascule changée autrement (noclip
    // tapé en console, boucle arrêtée par la disparition du bot, nouvelle carte...) le
    // laisserait périmé. Toutes les 0,2 s, il est renvoyé si l'état réel a changé.
    private void WatchToggles()
    {
        var player = Utilities.GetPlayers().FirstOrDefault(IsHuman);
        if (player is not null && !CurrentToggles(player).Equals(_menu.Toggles))
            RefreshHud(player);
    }

    private void RefreshHudSoon(CCSPlayerController player)
    {
        RefreshHud(player);
        AddTimer(0.8f, () => RefreshHud(player));
    }

    private void OnRadioKey(CCSPlayerController player, int key)
    {
        var entry = _menu.Press(key);
        switch (entry?.Kind)
        {
            case MenuActionKind.Chat:
                // Avant la commande : elle peut remplacer ce statut par son propre message
                // (ex. « Aucun checkpoint »).
                _hudStatus = $"{entry.Value.Label} ✓";
                _hudStatusClass = "";
                RunChatCommand(player, entry.Value.Argument);
                break;
            case MenuActionKind.App:
                // Exécutée par l'app, qui sonde GET /menu/actions et renvoie son état
                // (POST /hud/status → OnAppStatus). Sans app lancée, rien ne répond.
                if (!_appActions.IsAppConnected(AppActionQueue.NowSeconds()))
                {
                    // Personne pour l'exécuter : le dire plutôt que d'attendre en vain.
                    _hudStatus = "App Nade Studio non lancée";
                    _hudStatusClass = "Error";
                    break;
                }
                _appActions.Enqueue(entry.Value.Argument);
                _hudStatus = $"{entry.Value.Label}…";
                _hudStatusClass = "Info";
                break;
        }
        RefreshHudSoon(player);
    }

    private HookResult RunChatCommand(CCSPlayerController player, string text)
    {
        // Corrige un mismatch map serveur / lineup depuis le chat, sans passer par
        // l'app (voir aussi le hotkey F7 côté app, qui vise le même besoin en
        // mémorisant la map du dernier mismatch détecté). Pas de correspondance
        // exacte comme .rethrow/.clearnades ci-dessous : la map est un argument
        // libre, donc on parse le préfixe plutôt que de passer par le switch.
        const string changelevelPrefix = ".changelevel ";
        if (text.StartsWith(changelevelPrefix, System.StringComparison.OrdinalIgnoreCase))
        {
            var mapName = text[changelevelPrefix.Length..].Trim();
            Console.WriteLine($"[LineupCapturePlugin] .changelevel {mapName} reçu de {player.PlayerName}");
            Server.ExecuteCommand($"changelevel {mapName}");
            return HookResult.Handled; // masque la commande du chat des autres joueurs
        }

        switch (text.ToLowerInvariant())
        {
            case ".hud off":
                player.PrintToChat(ChatPrefix + (_hud.SetVisible(player, false) ? "HUD masqué" : "HUD introuvable (tape .hud)"));
                return HookResult.Handled;

            case ".hud on":
                player.PrintToChat(ChatPrefix + (_hud.SetVisible(player, true) ? "HUD affiché" : "HUD introuvable (tape .hud)"));
                return HookResult.Handled;

            case ".hud":
                // (Re)crée l'entité HUD sans attendre un début de round (utile après un
                // rechargement à chaud du plugin).
                _hud.Respawn();
                AddTimer(0.5f, () => RefreshHud(player));
                return HookResult.Handled;

            case ".rethrow":
                // sv_rethrow_last_grenade est une commande native sv_cheats parfaitement
                // fonctionnelle, mais un client connecté ne peut pas l'exécuter lui-même :
                // elle n'est pas marquée FCVAR_CLIENT_CAN_EXECUTE (confirmé en jeu : "Client
                // Novanef(0) tried to execute command sv_rethrow_last_grenade but it is not
                // marked FCVAR_CLIENT_CAN_EXECUTE"). ExecuteClientCommandFromServer contourne
                // cette restriction en l'exécutant dans le contexte du joueur depuis le
                // serveur — plus simple et plus fiable que reconstruire une grenade à la main
                // (tenté avant : la reconstruction manuelle butait sur des signatures mémoire
                // natives fragiles et spécifiques à un build, en plus d'être plus complexe
                // que nécessaire).
                Console.WriteLine($"[LineupCapturePlugin] .rethrow reçu de {player.PlayerName}");
                player.ExecuteClientCommandFromServer("sv_rethrow_last_grenade");
                return HookResult.Handled; // masque le ".rethrow" du chat des autres joueurs

            case ".wh":
                var on = _wallhack.Toggle();
                player.PrintToChat(ChatPrefix + (on ? "Wallhack activé." : "Wallhack désactivé."));
                RefreshHud(player);
                return HookResult.Handled;

            case ".clearnades":
                Console.WriteLine($"[LineupCapturePlugin] .clearnades reçu de {player.PlayerName}");
                Server.NextFrame(ClearGrenadesTimed); // hors du traitement de la commande, voir RemoveAllGrenadeEffects
                return HookResult.Handled; // masque le ".clearnades" du chat des autres joueurs

            case ".botplace":
                Console.WriteLine($"[LineupCapturePlugin] .botplace reçu de {player.PlayerName}");
                PlaceBotOnPlayer(player, ".botplace", ChooseFarthestBot);
                return HookResult.Handled; // masque le ".botplace" du chat des autres joueurs

            case ".botadd":
                // Comme .botplace, mais ne reprend jamais un bot déjà placé : permet d'en
                // poser plusieurs (un bot_add_* si tous ceux de l'équipe sont déjà placés).
                PlaceBotOnPlayer(player, ".botadd", ChooseUnplacedBot);
                return HookResult.Handled;

            case ".botkick":
                KickNearestBot(player);
                return HookResult.Handled;

            case ".botclear":
                // bot_kick sans argument retire tous les bots (et remet bot_quota à 0,
                // sinon le quota les ferait revenir) — même commande que l'app avant
                // une téléportation.
                Server.ExecuteCommand("bot_kick");
                player.PrintToChat(ChatPrefix + "Tous les bots ont été retirés.");
                return HookResult.Handled;

            case ".help":
                foreach (var (command, description) in ChatHelp.Commands)
                    player.PrintToChat($" {ChatColors.Magenta}{command}{ChatColors.Default} : {description}");
                return HookResult.Handled;

            case ".cp":
                SaveCheckpoint(player);
                return HookResult.Handled;

            case ".tp":
                GoToCheckpoint(player);
                return HookResult.Handled;

            case ".noclip":
                ToggleNoclip(player);
                return HookResult.Handled;

            case ".rec":
                // Bascule : démarre l'enregistrement, ou le termine s'il est en cours.
                if (_replay.Recording)
                    StopReplayRecording(player);
                else
                    StartReplayRecording(player);
                RefreshHud(player);
                return HookResult.Handled;

            case ".replay":
                RunReplay(player, loop: false);
                RefreshHud(player);
                return HookResult.Handled;

            case ".replayloop":
                RunReplay(player, loop: true);
                RefreshHud(player);
                return HookResult.Handled;

            case ".last":
                // Ramène au dernier lancer : dernière position au sol (avant le saut pour un
                // jumpthrow) avec l'angle au moment du lâcher — voir GrenadeTracker.RecordThrow.
                var last = _grenades.LastThrow;
                if (last is null)
                    player.PrintToChat(ChatPrefix + "Aucun lancer enregistré.");
                else
                    PlayerTeleport.SetPosAng(player, last.Position.X, last.Position.Y, last.Position.Z, last.Pitch, last.Yaw);
                return HookResult.Handled;

            default:
                return HookResult.Continue;
        }
    }

    private static bool IsHuman(CCSPlayerController? player) => player is { IsValid: true, IsBot: false };

    private static bool IsBotHitByHuman(CCSPlayerController? victim, CCSPlayerController? attacker)
        => victim is { IsValid: true, IsBot: true } && IsHuman(attacker);

    private static Vec3 ToVec3(Vector v) => new(v.X, v.Y, v.Z);

    private void RegisterGrenadeEvents()
    {
        // Point d'impact : la détonation des grenades du joueur humain uniquement (pas
        // celles des bots). "molotov" couvre aussi l'incendiaire CT, comme côté app.
        RegisterEventHandler<EventSmokegrenadeDetonate>((e, _) => OnDetonation(e.Userid, "smoke", e.X, e.Y, e.Z));
        RegisterEventHandler<EventFlashbangDetonate>((e, _) => OnDetonation(e.Userid, "flash", e.X, e.Y, e.Z));
        RegisterEventHandler<EventHegrenadeDetonate>((e, _) => OnDetonation(e.Userid, "he", e.X, e.Y, e.Z));
        RegisterEventHandler<EventMolotovDetonate>((e, _) => OnDetonation(e.Userid, "molotov", e.X, e.Y, e.Z));
        RegisterEventHandler<EventDecoyStarted>((e, _) => OnDetonation(e.Userid, "decoy", e.X, e.Y, e.Z));

        // Temps de vol : chronométré dès l'apparition du projectile (couvre .rethrow, qui
        // ne déclenche pas grenade_thrown). Le lanceur n'est renseigné qu'après le spawn :
        // vérifié au tick suivant, l'heure de lancer étant prise au spawn.
        RegisterListener<Listeners.OnEntitySpawned>(entity =>
        {
            var type = FlightTimer.ProjectileType(entity.DesignerName);
            if (type is null)
                return;
            var launched = Server.CurrentTime;
            var index = entity.Index;
            Server.NextFrame(() =>
            {
                var projectile = Utilities.GetEntityFromIndex<CBaseCSGrenadeProjectile>((int)index);
                if (projectile is null || !projectile.IsValid || FlightTimer.ProjectileType(projectile.DesignerName) != type)
                    return;
                if (IsHuman(projectile.Thrower.Value?.OriginalController.Value))
                    _flights.Launched(type, launched);
            });
        });

        // `.last` : position au saut + position/angle au lâcher.
        RegisterEventHandler<EventPlayerJump>((e, _) =>
        {
            var origin = e.Userid?.PlayerPawn.Value?.AbsOrigin;
            if (IsHuman(e.Userid) && origin is not null)
                _grenades.RecordJump(ToVec3(origin), Server.CurrentTime);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventGrenadeThrown>((e, _) =>
        {
            var pawn = e.Userid?.PlayerPawn.Value;
            if (IsHuman(e.Userid) && pawn?.AbsOrigin is not null && pawn.EyeAngles is not null)
            {
                var onGround = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
                _grenades.RecordThrow(ToVec3(pawn.AbsOrigin), pawn.EyeAngles.X, pawn.EyeAngles.Y, onGround, Server.CurrentTime);
            }
            return HookResult.Continue;
        });

        // Wallhack : contour posé sur chaque joueur qui (ré)apparaît — différé, le modèle du
        // pawn n'est pas encore défini au moment de l'événement — et retiré à sa mort ou
        // à sa déconnexion.
        RegisterEventHandler<EventPlayerSpawn>((e, _) =>
        {
            var spawned = e.Userid;
            if (spawned is { IsValid: true } && _wallhack.Enabled)
                AddTimer(0.2f, () => { if (spawned.IsValid) _wallhack.Attach(spawned); });
            // Bot de replay rangé, réapparu au spawn (redémarrage de round) : rangé de nouveau.
            if (spawned is { IsValid: true, IsBot: true } && _replay.ShouldPark(spawned.Slot))
                AddTimer(0.3f, () => { if (spawned.IsValid && _replay.ShouldPark(spawned.Slot)) ParkBot(spawned); });
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDeath>((e, _) =>
        {
            if (e.Userid is { IsValid: true } dead)
                _wallhack.Detach(dead.Slot);
            return HookResult.Continue;
        });
        // Replay : armes ramassées (ou achetées) pendant l'enregistrement.
        RegisterEventHandler<EventItemPickup>((e, _) =>
        {
            if (IsHuman(e.Userid) && _replay.Recording && ReplayPickupWeapon(e.Item) is { } weapon)
                _replay.RecordPickup(weapon, Server.CurrentTime);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDisconnect>((e, _) =>
        {
            if (e.Userid is { IsValid: true } gone)
            {
                _wallhack.Detach(gone.Slot);
                _wallhack.SetHidden(gone.Slot, false);
                _replay.ForgetBot(gone.Slot);
            }
            return HookResult.Continue;
        });

        // Tout bot (pas seulement celui de .botplace) apparaît avec ses PV internes élevés
        // et son armure complète — sinon un premier tir mortel le tuerait avant qu'on ait
        // pu rapporter ses vrais dégâts. Différé : le moteur équipe le pawn après l'événement.
        RegisterEventHandler<EventPlayerSpawn>((e, _) =>
        {
            var spawned = e.Userid;
            if (spawned is { IsValid: true, IsBot: true })
            {
                // Réapparu (nouveau round) ou nouveau bot sur un slot libéré : plus à sa
                // place, .botadd peut le reprendre.
                _bots.Forget(spawned.Slot);
                AddTimer(0.1f, () =>
                {
                    if (!spawned.IsValid)
                        return;
                    spawned.GiveNamedItem("item_assaultsuit");
                    RestoreBotKit(spawned);
                });
            }
            return HookResult.Continue;
        });

        // Stats sur bot : durée de flash, dégâts des grenades et des armes. Les dégâts
        // sont ceux d'un vrai ennemi grâce au friendly fire à 100 % (ff_damage_reduction_*
        // à 1, voir server-cfg/gamemode_competitive_server.cfg) : le bot de .botplace est
        // dans l'équipe du joueur.
        RegisterEventHandler<EventPlayerBlind>((e, _) =>
        {
            if (IsBotHitByHuman(e.Userid, e.Attacker))
            {
                e.Attacker!.PrintToChat(ChatPrefix + BotStatsMessages.Flash(e.Userid!.PlayerName, e.BlindDuration, Chat));
                RestoreBotAngles(e.Userid);
            }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerHurt>((e, _) =>
        {
            var victim = e.Userid;
            var attacker = e.Attacker;
            if (!IsBotHitByHuman(victim, attacker))
                return HookResult.Continue;

            RestoreBotAngles(victim!);
            switch (GrenadeTracker.ClassifyDamageWeapon(e.Weapon))
            {
                case DamageKind.He:
                    attacker!.PrintToChat(ChatPrefix + BotStatsMessages.He(victim!.PlayerName, e.DmgHealth, Chat));
                    break;
                case DamageKind.Weapon:
                    var active = attacker!.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
                    var weapon = BotStatsMessages.ShotWeapon(
                        e.Weapon, active?.DesignerName, active is null ? null : GetSpawnDesignerName(active));
                    attacker.PrintToChat(ChatPrefix + BotStatsMessages.Shot(weapon, e.Hitgroup, victim!.PlayerName, e.DmgHealth, Chat));
                    break;
                case DamageKind.Fire:
                    _fireDamage.Add(victim!.Slot, e.DmgHealth, Server.CurrentTime);
                    _fireVictimNames[victim.Slot] = victim.PlayerName;
                    AddTimer((float)FireDamageAggregator.QuietSeconds + 0.05f, FlushFireDamage);
                    break;
                default:
                    return HookResult.Continue;
            }

            RestoreBotKit(victim!);
            return HookResult.Continue;
        });
    }

    private HookResult OnDetonation(CCSPlayerController? thrower, string grenadeType, float x, float y, float z)
    {
        if (IsHuman(thrower))
        {
            _grenades.RecordDetonation(grenadeType, new Vec3(x, y, z));
            if (_flights.Detonated(grenadeType, Server.CurrentTime) is { } flight)
                thrower!.PrintToChat(ChatPrefix + BotStatsMessages.Flight(grenadeType, flight, Chat));
            RefreshHud(thrower!);
        }
        return HookResult.Continue;
    }

    private void FlushFireDamage()
    {
        var human = Utilities.GetPlayers().FirstOrDefault(IsHuman);
        foreach (var (victim, total) in _fireDamage.Flush(Server.CurrentTime))
        {
            var name = _fireVictimNames.Remove(victim, out var n) ? n : "bot";
            human?.PrintToChat(ChatPrefix + BotStatsMessages.Fire(name, total, Chat));
        }
    }

    // Après chaque dégât (et à l'apparition), le bot retrouve ses PV internes élevés et
    // une armure pleine avec casque : chaque coup est mesuré sur un ennemi « neuf », le
    // bot ne meurt jamais et on enchaîne les essais. SetStateChanged force la propagation
    // réseau des champs (même piège que m_iHideHUD, voir CLAUDE.md).
    private static void RestoreBotKit(CCSPlayerController bot)
    {
        var pawn = bot.PlayerPawn.Value;
        if (pawn is null || !pawn.IsValid)
            return;

        pawn.Health = BotHealth;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        pawn.ArmorValue = 100;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        if (pawn.ItemServices is { } itemServices)
            new CCSPlayer_ItemServices(itemServices.Handle).HasHelmet = true;
    }

    // Place le bot le plus éloigné de la même équipe que le joueur exactement où celui-ci se
    // trouve (position, angle, crouch, arme/grenade en main) ; en ajoute un via bot_add_t/
    // bot_add_ct si son équipe n'en a aucun. Technique reprise d'OpenPrefirePrac
    // (github.com/lengran/OpenPrefirePrac, plugin de practice CS2 en production réelle),
    // seul exemple trouvé qui force fiablement le crouch d'un bot :
    // - `CCSPlayerPawn.MovementServices` est typé `CPlayer_MovementServices` (classe de
    //   base) mais l'objet réel est un `CCSPlayer_MovementServices`, qui expose `DuckAmount`
    //   (absent de la classe de base — confirmé par reflection sur le SDK) ; on le récupère
    //   en reconstruisant le wrapper depuis le même `Handle`.
    // - `CCSPlayerPawn.Bot.IsCrouching` (le bot IA natif, présent uniquement sur les pawns
    //   de bot) doit aussi être positionné, sinon l'IA du bot peut re-redresser le pawn.
    // - Les deux sont appliqués via `AddTimer` (0.05s puis 0.1s) plutôt qu'immédiatement,
    //   comme dans OpenPrefirePrac — écrire ces champs dans le même tick que `Teleport()`
    //   n'a pas semblé fiable pour eux (raison exacte non documentée côté OpenPrefirePrac,
    //   repris tel quel par prudence plutôt que de re-tester une variante plus simple).
    // bot_add_t/bot_add_ct ajoutent un bot à l'équipe demandée (repris d'OpenPrefirePrac) ;
    // il n'existe pas de commande bot_add générique prenant l'équipe en paramètre.
    private const int MaxBotAddAttempts = 4;

    // Un bot placé touché pivotait une fois vers une direction fixe : mesuré via
    // /debug/player_positions, ses yeux restent à l'angle du setang jusqu'au dégât, puis
    // rejoignent en ~1 s sa visée interne (Bot.LookYaw/LookPitch, restée sur l'ancienne
    // direction) et oscillent autour — le dégât réveille l'IA. On la rendort, on aligne sa
    // visée interne sur l'angle de placement et on remet les yeux, au tick suivant puis
    // un peu plus tard, faute de savoir exactement quand le moteur réveille le bot.
    private void RestoreBotAngles(CCSPlayerController bot)
    {
        if (_bots.PlacedAngles(bot.Slot) is not { } angles)
            return;

        var setang = FormattableString.Invariant($"setang {angles.Pitch} {angles.Yaw} 0");
        void Apply()
        {
            if (!bot.IsValid || bot.PlayerPawn.Value?.Bot is not { } ai)
                return;
            ai.IsSleeping = true;
            ai.LookPitch = angles.Pitch;
            ai.LookYaw = angles.Yaw;
            bot.ExecuteClientCommandFromServer(setang);
        }
        Server.NextFrame(Apply);
        AddTimer(0.2f, Apply);
    }

    // Bots vivants (pawn positionné), éventuellement restreints à une équipe.
    private static List<CCSPlayerController> AliveBots(CsTeam? team = null)
        => Utilities.GetPlayers()
            .Where(p => p is { IsValid: true, IsBot: true, PawnIsAlive: true } && (team is null || p.Team == team)
                        && p.PlayerPawn.Value?.AbsOrigin != null)
            .ToList();

    private static BotInfo ToBotInfo(CCSPlayerController bot) => new(bot.Slot, ToVec3(bot.PlayerPawn.Value!.AbsOrigin!));

    private CCSPlayerController? ChooseFarthestBot(List<CCSPlayerController> teamBots, Vector origin)
        => teamBots.OrderByDescending(p => DistanceSquared(p.PlayerPawn.Value!.AbsOrigin!, origin)).FirstOrDefault();

    private CCSPlayerController? ChooseUnplacedBot(List<CCSPlayerController> teamBots, Vector origin)
    {
        var slot = _bots.ChooseBotToAdd(teamBots.Select(ToBotInfo));
        return teamBots.FirstOrDefault(b => b.Slot == slot);
    }

    private void KickNearestBot(CCSPlayerController player)
    {
        var origin = player.PlayerPawn.Value?.AbsOrigin;
        if (origin is null)
            return;

        // Le bot de replay (rangé sous la carte entre deux replays) n'est pas concerné.
        var bots = AliveBots().Where(b => b.Slot != _replay.BotSlot).ToList();
        var slot = BotRoster.ChooseBotToKick(bots.Select(ToBotInfo), ToVec3(origin));
        var bot = bots.FirstOrDefault(b => b.Slot == slot);
        if (bot is null)
        {
            player.PrintToChat(ChatPrefix + "Aucun bot à retirer.");
            return;
        }

        // bot_kick <nom> (plutôt que kickid) décrémente bot_quota : le bot n'est pas
        // remplacé aussitôt par le quota.
        var name = bot.PlayerName;
        _bots.Forget(bot.Slot);
        Server.ExecuteCommand($"bot_kick \"{name}\"");
        player.PrintToChat(ChatPrefix + $"{Chat.Name}{name}{Chat.Default} retiré.");
    }

    private void PlaceBotOnPlayer(
        CCSPlayerController player,
        string commandName,
        Func<List<CCSPlayerController>, Vector, CCSPlayerController?> chooseBot,
        int botAddAttempt = 0)
    {
        if (!player.IsValid)
            return;

        var humanPawn = player.PlayerPawn.Value;
        if (humanPawn?.AbsOrigin is null || humanPawn.EyeAngles is null)
            return;

        var origin = humanPawn.AbsOrigin;
        var team = player.Team;
        // Le bot de replay reste réservé à la page Replay.
        var bot = chooseBot(AliveBots(team).Where(b => b.Slot != _replay.BotSlot).ToList(), origin);

        var botPawn = bot?.PlayerPawn.Value;
        if (bot is null || botPawn is null)
        {
            if (botAddAttempt >= MaxBotAddAttempts)
            {
                Console.WriteLine($"[LineupCapturePlugin] {commandName} : impossible d'obtenir un bot dans l'équipe {team} (bot_add_* sans effet après {MaxBotAddAttempts} tentatives)");
                player.PrintToChat(ChatPrefix + "Impossible d'ajouter un bot.");
                return;
            }

            // Aucun bot dans l'équipe du joueur : on en ajoute un, puis on retente le
            // placement une fois qu'il a rejoint (le spawn n'est pas synchrone — même délai
            // de 0.5s qu'OpenPrefirePrac avant de manipuler un bot fraîchement ajouté).
            Server.ExecuteCommand(team == CsTeam.Terrorist ? "bot_add_t" : "bot_add_ct");
            AddTimer(0.5f, () => PlaceBotOnPlayer(player, commandName, chooseBot, botAddAttempt + 1));
            return;
        }

        _bots.MarkPlaced(bot.Slot, humanPawn.EyeAngles.X, humanPawn.EyeAngles.Y);

        // Sans ça, le bot continue de bouger et de tourner la tête selon sa propre IA
        // (poursuite d'ennemi mémorisé, chemin de patrouille, visée...) juste après le
        // placement — confirmé en conditions réelles. Deux mécanismes combinés :
        // - MOVETYPE_NONE fige la position exactement là où on la met, sans aucune
        //   simulation physique — MOVETYPE_VPHYSICS (technique d'origine d'OpenPrefirePrac,
        //   utilisée pour ses bots-cibles fraîchement spawnés) laisse le moteur physique
        //   chercher un repos, ce qui a fait flotter légèrement le bot au-dessus du sol ici
        //   (bot repositionné en pleine partie, pas à l'instant du spawn comme chez eux).
        // - `Bot.IsSleeping` (champ natif CCSBot, trouvé par reflection sur le SDK, sans
        //   équivalent connu côté OpenPrefirePrac) coupe la prise de décision de l'IA
        //   (combat, patrouille, visée) sans tuer le bot — nécessaire ici puisqu'on agit sur
        //   un bot déjà vivant et actif, contrairement à OpenPrefirePrac qui figeait toujours
        //   un bot juste après son spawn, avant que son IA ne s'engage.
        FreezeBot(botPawn);
        botPawn.Bot!.IsSleeping = true;
        botPawn.Bot.LookPitch = humanPawn.EyeAngles.X; // visée interne, voir RestoreBotAngles
        botPawn.Bot.LookYaw = humanPawn.EyeAngles.Y;

        // Teleport() penche tout le corps/hitbox dès qu'un pitch non nul est passé (même
        // limitation moteur documentée pour la téléportation du joueur, voir CLAUDE.md et
        // HttpApiServer.TeleportPlayer — confirmée aussi sur un bot en conditions réelles,
        // corps tourné selon un axe horizontal). Un bot est un "fake client" (FL_FAKECLIENT)
        // et non un vrai joueur sans client réseau, donc setpos/setang via
        // ExecuteClientCommandFromServer — la solution qui fonctionne pour le joueur humain,
        // un chemin de code natif différent de Teleport() — s'applique de la même façon.
        PlayerTeleport.SetPosAng(bot, origin.X, origin.Y, origin.Z, humanPawn.EyeAngles.X, humanPawn.EyeAngles.Y);

        var isCrouching = new CCSPlayer_MovementServices(humanPawn.MovementServices!.Handle).Ducked;
        var botMovement = new CCSPlayer_MovementServices(botPawn.MovementServices!.Handle);
        AddTimer(0.05f, () => botMovement.DuckAmount = isCrouching ? 1 : 0);
        AddTimer(0.1f, () => botPawn.Bot!.IsCrouching = isCrouching);

        var humanWeapon = humanPawn.WeaponServices?.ActiveWeapon.Value;
        if (humanWeapon != null)
        {
            // Sans mettre l'argent à 0, le bot se rachetait sa propre arme par défaut juste
            // après RemoveWeapons — son IA économique la lui rend aussitôt. Technique
            // reprise d'OpenPrefirePrac (`SetMoney(bot, 0)` avant `RemoveWeapons`/
            // `GiveNamedItem`).
            SetMoney(bot, 0);
            bot.RemoveWeapons();
            bot.GiveNamedItem(GetSpawnDesignerName(humanWeapon));
        }

        // Kevlar + casque comme un vrai ennemi équipé (RemoveWeapons peut retirer
        // l'armure donnée au spawn par mp_free_armor 2), et PV internes élevés.
        bot.GiveNamedItem("item_assaultsuit");
        RestoreBotKit(bot);
    }

    // Certaines paires d'armes ont un classname moteur commun UNE FOIS SPAWNÉES (le jeu le
    // renomme après coup pour l'I/O — documenté sur le Valve Developer Wiki : "There are
    // weapon classes whose entities initially have an identical classname keyvalue after
    // being spawned, even though they were created from different classnames", ex.
    // weapon_mp5sd/weapon_mp7 deviennent tous deux "weapon_mp7", pareil pour m4a1/m4a1-s,
    // hkp2000/usp-s, deagle/r8, et tous les couteaux sauf le couteau par défaut).
    // `CBasePlayerWeapon.DesignerName` lu après spawn renvoie donc systématiquement ce nom
    // déjà fusionné ("weapon_m4a1" que ce soit un m4a4 ou un m4a1-s) — le repasser tel quel
    // à `GiveNamedItem` ne peut redonner que la variante de base. Le nom d'origine (celui
    // qui déterminait le vrai modèle/comportement à la création, avant la fusion) reste
    // lisible sur la donnée statique de l'arme (`VData`, le script de l'arme chargé une
    // fois par le jeu, indépendant du renommage par-entité) — plus général qu'une table
    // écrite à la main par paire connue.
    private static string GetSpawnDesignerName(CBasePlayerWeapon weapon)
        => weapon.GetVData<CCSWeaponBaseVData>()?.Name ?? weapon.DesignerName;

    // --- Page Mouvement : entraînement aux sauts et mouvements difficiles ---

    // Checkpoint du joueur (un seul joueur humain supposé, voir CLAUDE.md).
    private LastThrow? _checkpoint;

    private void SaveCheckpoint(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn?.AbsOrigin is null || pawn.EyeAngles is null)
            return;
        _checkpoint = new LastThrow(ToVec3(pawn.AbsOrigin), pawn.EyeAngles.X, pawn.EyeAngles.Y);
        player.PrintToChat(ChatPrefix + "Checkpoint placé.");
    }

    private void GoToCheckpoint(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (_checkpoint is not { } cp)
        {
            _hudStatus = "Aucun checkpoint : place-en un (5)";
            _hudStatusClass = "Error";
            player.PrintToChat(ChatPrefix + "Aucun checkpoint.");
            return;
        }
        if (pawn is null)
            return;
        // Vitesse remise à zéro (on repart à l'arrêt), sans passer d'angle à Teleport()
        // qui penche le corps (voir PlayerTeleport.SetPosAng).
        pawn.Teleport(null, null, new Vector(0, 0, 0));
        PlayerTeleport.SetPosAng(player, cp.Position.X, cp.Position.Y, cp.Position.Z, cp.Pitch, cp.Yaw);
    }

    private void ToggleNoclip(CCSPlayerController player)
    {
        // `noclip` bascule le mode (sv_cheats 1, comme setpos) ; l'état réel est relu au
        // tick suivant pour le HUD.
        player.ExecuteClientCommandFromServer("noclip");
        Server.NextFrame(() =>
        {
            var pawn = player.PlayerPawn.Value;
            if (!player.IsValid || pawn is null)
                return;
            var on = CurrentToggles(player).Noclip;
            _hudStatus = on ? "Noclip activé" : "Noclip désactivé";
            _hudStatusClass = on ? "Info" : "";
            RefreshHud(player);
        });
    }

    private static void SetMoney(CCSPlayerController player, int amount)
    {
        var moneyServices = player.InGameMoneyServices;
        if (moneyServices is null)
            return;

        moneyServices.Account = amount;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    // Argent infini en practice : après chaque achat du joueur, son argent revient au
    // plafond du serveur (mp_maxmoney, 60000 dans server-cfg/prac.cfg). Différé d'un tick :
    // le moteur débite l'achat après l'événement. Le masquage de l'argent pendant une
    // capture (ReplicateConVar côté client) ne change pas la convar serveur lue ici.
    private void RegisterInfiniteMoney()
    {
        RegisterEventHandler<EventItemPurchase>((e, _) =>
        {
            var buyer = e.Userid;
            if (IsHuman(buyer))
                Server.NextFrame(() =>
                {
                    var max = ConVar.Find("mp_maxmoney")?.GetPrimitiveValue<int>() ?? 16000;
                    if (buyer!.IsValid)
                        SetMoney(buyer, max);
                });
            return HookResult.Continue;
        });
    }

    // --- Page Replay : enregistrement d'une séquence, rejouée par un bot dédié ---
    //
    // L'enregistrement de tous les inputs (déplacements subtick, visée, boutons dont tir et
    // grenades, changements d'arme) et leur rejeu par le bot sont faits par
    // CS2-Bot-Controller (XBribo, AGPL-3.0), installé à côté sur le serveur : on le pilote
    // par ses commandes (css_record/css_stoprecord/css_replay/css_stopreplay) exécutées
    // pour le joueur, sans référencer son API (licence). Notre plugin garde le point de
    // départ, la durée et la boucle (ReplaySession) : css_replay ne sait pas boucler.
    private const string ReplayRecordingName = "nadestudio";
    private const float ReplayLoopGapSeconds = 1f;

    private void StartReplayRecording(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn?.AbsOrigin is null || pawn.EyeAngles is null)
            return;
        var owned = pawn.WeaponServices?.MyWeapons
            .Select(h => h.Value)
            .Where(w => w is { IsValid: true })
            .Select(w => w!)
            .ToList() ?? new List<CBasePlayerWeapon>();
        var weapons = owned.Select(GetSpawnDesignerName).ToList();
        var defIndexes = new Dictionary<string, ushort>();
        foreach (var w in owned)
            defIndexes[GetSpawnDesignerName(w)] = w.AttributeManager.Item.ItemDefinitionIndex;
        var error = _replay.StartRecording(
            ToVec3(pawn.AbsOrigin), pawn.EyeAngles.X, pawn.EyeAngles.Y, Server.CurrentTime, weapons, defIndexes, GroundWeapons());
        if (error is not null)
        {
            player.PrintToChat(ChatPrefix + error);
            return;
        }
        StopReplayBot(player);
        player.ExecuteClientCommandFromServer($"css_record {ReplayRecordingName}");
        player.PrintToChat(ChatPrefix + $"{Chat.Lethal}● Enregistrement{Chat.Default} — point de départ mémorisé.");
    }

    private void StopReplayRecording(CCSPlayerController player)
    {
        var error = _replay.StopRecording(Server.CurrentTime, GroundWeapons());
        if (error is not null)
        {
            player.PrintToChat(ChatPrefix + error);
            return;
        }
        player.ExecuteClientCommandFromServer("css_stoprecord");
        player.PrintToChat(ChatPrefix + "Enregistrement terminé : 6 pour rejouer, 7 en boucle.");
    }

    private void RunReplay(CCSPlayerController player, bool loop)
    {
        var request = _replay.Replay(loop);
        if (request.Error is not null)
        {
            player.PrintToChat(ChatPrefix + request.Error);
            return;
        }
        if (request.StopLoop)
        {
            ParkReplayBot(player);
            player.PrintToChat(ChatPrefix + "Boucle arrêtée.");
            return;
        }
        _replayTimer?.Kill();
        _replayTimer = null;
        var plan = request.Plan!.Value;
        WithReplayBot(player, bot => PlayReplay(player, bot, plan));
    }

    // Bot dédié : réutilisé tant qu'il est là (rangé entre deux replays, voir ParkBot), sinon
    // ajouté dans l'équipe du joueur (bot_add_*, rejoint en ~0,5 s comme pour .botadd).
    private void WithReplayBot(CCSPlayerController player, Action<CCSPlayerController> play, HashSet<int>? before = null, int attempt = 0)
    {
        if (!player.IsValid)
            return;
        if (_replay.BotSlot is { } slot && Utilities.GetPlayerFromSlot(slot) is { IsValid: true, IsBot: true, PawnIsAlive: true } existing)
        {
            if (_replay.CanReuseBot((int)player.Team))
            {
                play(existing);
                return;
            }
            // Le joueur a changé d'équipe : bot remplacé par un de sa nouvelle équipe.
            _replay.ForgetBot(slot);
            _wallhack.SetHidden(slot, false);
            existing.RemoveWeapons();
            Server.ExecuteCommand($"bot_kick \"{existing.PlayerName}\"");
        }

        var team = player.Team;
        if (before is not null)
        {
            var added = AliveBots(team).FirstOrDefault(b => !before.Contains(b.Slot));
            if (added is not null)
            {
                _replay.AssignBot(added.Slot, (int)team);
                _bots.Forget(added.Slot);
                player.PrintToChat(ChatPrefix + $"Bot de replay : {Chat.Name}{added.PlayerName}{Chat.Default}.");
                play(added);
                return;
            }
            if (attempt >= MaxBotAddAttempts)
            {
                player.PrintToChat(ChatPrefix + "Impossible d'ajouter le bot de replay.");
                return;
            }
        }

        var known = before ?? Utilities.GetPlayers().Where(p => p is { IsValid: true, IsBot: true }).Select(p => p.Slot).ToHashSet();
        Server.ExecuteCommand(team == CsTeam.Terrorist ? "bot_add_t" : "bot_add_ct");
        AddTimer(0.5f, () => WithReplayBot(player, play, known, attempt + 1));
    }

    private void PlayReplay(CCSPlayerController player, CCSPlayerController bot, ReplayPlan plan)
    {
        var pawn = bot.PlayerPawn.Value;
        if (!player.IsValid || !bot.IsValid || pawn is null)
            return;

        // Un bot figé par .botplace (MOVETYPE_NONE, IA endormie) ne pourrait pas rejouer.
        pawn.MoveType = MoveType_t.MOVETYPE_WALK;
        Schema.SetSchemaValue(pawn.Handle, "CBaseEntity", "m_nActualMoveType", (byte)MoveType_t.MOVETYPE_WALK);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
        if (pawn.Bot is { } ai)
            ai.IsSleeping = false;

        var generation = ++_replayGeneration;
        _replay.MarkPlaying();
        // Rangé dans l'équipe adverse (voir ReplaySession.ParkPosition) : retour dans celle
        // du joueur pour le replay.
        if (bot.TeamNum != _replay.BotTeam)
            bot.SwitchTeam((CsTeam)_replay.BotTeam);
        if (_wallhack.SetHidden(bot.Slot, false))
            _wallhack.Attach(bot);
        CleanReplayGround(bot);
        EquipReplayBot(bot, plan);
        foreach (var pickup in plan.Ground.Gives)
            AddTimer(0.1f + (float)ReplayInventory.GiveDelay(pickup.Offset), () =>
            {
                if (generation == _replayGeneration && bot.IsValid)
                    GiveReplayPickup(bot, pickup.Weapon);
            });
        // Ramassage au sol : le bot ramasse lui-même l'arme remise en place ; donnée en
        // secours s'il ne l'a pas (un joueur l'a prise avant lui).
        foreach (var pickup in plan.Ground.Fallbacks)
            AddTimer(0.1f + (float)(pickup.Offset + ReplayGround.FallbackDelaySeconds), () =>
            {
                if (generation == _replayGeneration && bot.IsValid
                    && !ReplayBotWeapons(bot).Any(w => GetSpawnDesignerName(w) == pickup.Weapon))
                    GiveReplayPickup(bot, pickup.Weapon);
            });
        PlayerTeleport.SetPosAng(bot, plan.Start.X, plan.Start.Y, plan.Start.Z, plan.Pitch, plan.Yaw);
        AddTimer(0.1f, () =>
        {
            if (player.IsValid && bot.IsValid)
                player.ExecuteClientCommandFromServer($"css_replay {bot.Slot} {ReplayRecordingName}");
        });

        // Fin de la séquence : on recommence (boucle) ou le bot s'en va (une fois).
        _replayTimer = AddTimer((float)plan.Duration + ReplayLoopGapSeconds, () =>
        {
            _replayTimer = null;
            if (!plan.Loop)
                ParkReplayBot(player);
            else if (_replay.Looping && bot.IsValid)
                PlayReplay(player, bot, plan);
        });
    }

    // Mêmes armes que le joueur au début de l'enregistrement, même arme en main : le
    // replay change d'arme par identifiant d'arme (voir ReplayInventory). Comme .botplace :
    // argent à 0 pour que l'IA ne rachète rien, noms d'origine (VData).
    private void EquipReplayBot(CCSPlayerController bot, ReplayPlan plan)
    {
        SetMoney(bot, 0);
        bot.RemoveWeapons();
        // Inventaire vide : chaque arme donnée pour le sol arrive dans ses mains et peut être
        // lâchée (avec une arme au même emplacement, elle tomberait aux pieds du bot).
        PrepareReplayGround(bot, plan.Ground);
        if (plan.Loadout.Count == 0)
            return;
        foreach (var weapon in plan.Loadout)
            bot.GiveNamedItem(weapon);
        bot.GiveNamedItem("item_assaultsuit");
        RestoreBotKit(bot);

        // L'arme en main n'est pas forcée (m_hActiveWeapon écrit à la main = ancien modèle
        // resté affiché, couteau et M4 dans la même main) : au premier tick, le replay
        // sélectionne lui-même l'arme enregistrée, trouvée grâce aux identifiants alignés.
        Server.NextFrame(() =>
        {
            if (!bot.IsValid)
                return;
            // Couteau du joueur pas donné (refusé par le jeu ou CS#) : couteau de base, dont
            // l'identifiant est aligné juste après sur celui du joueur.
            if (plan.Loadout.Any(ReplayInventory.IsKnife) && !ReplayBotWeapons(bot).Any(w => ReplayInventory.IsKnife(GetSpawnDesignerName(w))))
                bot.GiveNamedItem(bot.Team == CsTeam.Terrorist ? "weapon_knife_t" : "weapon_knife");

            Server.NextFrame(() =>
            {
                if (bot.IsValid)
                    AlignReplayDefIndexes(bot, plan.DefIndexes);
            });
        });
    }

    private static List<CBasePlayerWeapon> ReplayBotWeapons(CCSPlayerController bot) =>
        bot.PlayerPawn.Value?.WeaponServices?.MyWeapons
            .Select(h => h.Value)
            .Where(w => w is { IsValid: true })
            .Select(w => w!)
            .ToList() ?? new List<CBasePlayerWeapon>();

    // Identifiant d'arme du joueur posé sur l'arme du bot (couteau à skin : le bot n'a que le
    // modèle, ou le couteau de base). Côté serveur seulement : c'est ce que lit le replay,
    // l'apparence chez le client ne change pas.
    private static void AlignReplayDefIndexes(CCSPlayerController bot, IReadOnlyDictionary<string, ushort> recorded)
    {
        foreach (var weapon in ReplayBotWeapons(bot))
            if (ReplayInventory.WantedDefIndex(GetSpawnDesignerName(weapon), recorded) is { } def)
                weapon.AttributeManager.Item.ItemDefinitionIndex = def;
    }

    // Arme ramassée ou achetée pendant l'enregistrement : l'ancienne arme du même emplacement
    // est retirée d'abord (donnée en plus, la nouvelle tombait par terre).
    private static void GiveReplayPickup(CCSPlayerController bot, string weapon)
    {
        var owned = ReplayBotWeapons(bot);
        var plan = ReplayInventory.PlanPickup(owned.Select(GetSpawnDesignerName), weapon);
        foreach (var name in plan.Remove)
            if (owned.FirstOrDefault(w => GetSpawnDesignerName(w) == name) is { } old)
                bot.RemoveItemByDesignerName(old.DesignerName);
        if (plan.Give)
            bot.GiveNamedItem(weapon);
    }

    // Fin d'un replay ou arrêt de la boucle : le bot n'est pas retiré (le suivant démarre
    // sans attendre l'arrivée d'un bot), mais vidé de ses armes et rangé hors de vue. Le
    // sol est nettoyé comme avant.
    private void ParkReplayBot(CCSPlayerController player)
    {
        StopReplayBot(player);
        if (_replay.BotSlot is not { } slot || Utilities.GetPlayerFromSlot(slot) is not { IsValid: true, IsBot: true } bot)
        {
            CleanReplayGround(null);
            return;
        }
        CleanReplayGround(bot);
        bot.RemoveWeapons();
        ParkBot(bot);
    }

    // Figé en vol (MOVETYPE_NONE, comme .botplace), IA endormie, très haut au-dessus de la
    // carte, sans contour de wallhack ; exclu de .botplace/.botadd/.botkick par son slot (ReplaySession.BotSlot).
    private void ParkBot(CCSPlayerController bot)
    {
        _replay.MarkParked(Server.CurrentTime);
        _wallhack.SetHidden(bot.Slot, true);
        // Équipe adverse pendant l'attente : un ennemi non repéré n'est pas au radar (un
        // coéquipier y restait, et dézoomait le radar automatique).
        var parkTeam = ReplaySession.ParkTeam(_replay.BotTeam);
        if (bot.TeamNum != parkTeam)
            bot.SwitchTeam((CsTeam)parkTeam);
        var pawn = bot.PlayerPawn.Value;
        if (pawn is null)
            return;
        if (pawn.Bot is { } ai)
            ai.IsSleeping = true;
        FreezeBot(pawn);
        HoldParkedBot();
    }

    // Bot rangé maintenu en place à chaque tick (OnTick) : ni MOVETYPE_NONE (la gravité
    // s'applique encore, mesuré : chute de 12000 jusqu'au toit de la carte) ni le noclip
    // (le bot reçoit encore un input « monter », il s'envolait) ne le tiennent en l'air.
    // pawn.Teleport côté serveur, vitesse nulle (l'inclinaison du corps qu'il donne avec un
    // pitch non nul est sans importance : pitch 0, bot hors de vue).
    private void HoldParkedBot()
    {
        if (_replay.BotSlot is not { } slot || !_replay.ShouldPark(slot)
            || Utilities.GetPlayerFromSlot(slot) is not { IsValid: true, PawnIsAlive: true } bot
            || bot.PlayerPawn.Value is not { AbsOrigin: { } origin } pawn)
            return;
        var park = ReplaySession.ParkPosition;
        if (DistanceSquared(ToVec3(origin), park) < 1)
            return;
        pawn.Teleport(new Vector(park.X, park.Y, park.Z), new QAngle(0, 0, 0), new Vector(0, 0, 0));
    }

    // --- Armes au sol du replay (voir ReplayGround) ---

    internal object DebugReplayGround(string op, string? name, float x, float y, float z)
    {
        switch (op)
        {
            case "spawn" when name is not null:
                // Comme au replay : via un bot (inventaire vidé, arme donnée, lâchée, placée).
                var anyBot = Utilities.GetPlayers().FirstOrDefault(p => p is { IsValid: true, IsBot: true, PawnIsAlive: true });
                if (anyBot is null)
                    return new { error = "pas de bot" };
                anyBot.RemoveWeapons();
                SpawnGroundWeaponVia(anyBot, new GroundWeapon(0, name, new Vec3(x, y, z), new Vec3(0, 0, 0)));
                break;
            case "clean":
                CleanReplayGround(null);
                break;
            case "park":
                // Range le bot de replay comme à la fin d'un replay ; ?name= désigne le bot
                // (après un rechargement du plugin, qui oublie le bot de replay).
                if (name is not null && Utilities.GetPlayers().FirstOrDefault(p => p is { IsValid: true, IsBot: true } && p.PlayerName == name) is { } named)
                    _replay.AssignBot(named.Slot, named.TeamNum);
                if (Utilities.GetPlayers().FirstOrDefault(IsHuman) is { } human)
                    ParkReplayBot(human);
                break;
        }
        return new { restored = _restoredWeapons.ToList(), ground = GroundWeapons() };
    }

    // Copies d'armes remises au sol par le plugin (index d'entité), retirées au nettoyage.
    private readonly List<uint> _restoredWeapons = new();

    // Armes au sol (sans propriétaire), en un seul parcours des entités (cf. CLAUDE.md).
    private static List<GroundWeapon> GroundWeapons()
    {
        var ground = new List<GroundWeapon>();
        foreach (var entity in Utilities.GetAllEntities())
        {
            if (!entity.IsValid || !entity.DesignerName.StartsWith("weapon_", StringComparison.Ordinal))
                continue;
            var weapon = entity.As<CBasePlayerWeapon>();
            if (weapon.OwnerEntity.Value is { IsValid: true } || weapon.AbsOrigin is null || weapon.AbsRotation is null)
                continue;
            ground.Add(new GroundWeapon(
                weapon.Index, GetSpawnDesignerName(weapon), ToVec3(weapon.AbsOrigin),
                new Vec3(weapon.AbsRotation.X, weapon.AbsRotation.Y, weapon.AbsRotation.Z)));
        }
        return ground;
    }

    // Sol remis comme au début de l'enregistrement : armes lâchées par le joueur retirées
    // (celle échangée avec E gênait le ramassage du bot), armes ramassées recréées en place
    // par le bot de replay, inventaire vide (voir SpawnGroundWeaponVia).
    private void PrepareReplayGround(CCSPlayerController bot, GroundPlan ground)
    {
        var current = GroundWeapons();
        foreach (var dropped in ground.Remove)
            if (current.Any(w => w.Entity == dropped.Entity && w.Name == dropped.Name))
                Utilities.GetEntityFromIndex<CBasePlayerWeapon>((int)dropped.Entity)?.Remove();

        foreach (var picked in ground.Restore)
            if (!current.Any(w => w.Name == picked.Name && DistanceSquared(w.Position, picked.Position) < 16 * 16))
                SpawnGroundWeaponVia(bot, picked);
    }

    // Arme posée au sol via le bot : donnée (entité d'arme initialisée par le jeu), lâchée,
    // puis placée. CreateEntityByName + DispatchSpawn d'une arme fait planter le serveur.
    private bool SpawnGroundWeaponVia(CCSPlayerController bot, GroundWeapon target)
    {
        var services = bot.PlayerPawn.Value?.ItemServices?.As<CCSPlayer_ItemServices>();
        if (services is null)
            return false;
        var before = ReplayBotWeapons(bot).Select(w => w.Index)
            .Concat(GroundWeapons().Select(w => w.Entity)).ToHashSet();
        bot.GiveNamedItem(target.Name);
        // Dans les mains du bot, ou déjà par terre si son emplacement était pris.
        var weapon = ReplayBotWeapons(bot).FirstOrDefault(w => !before.Contains(w.Index));
        if (weapon is not null && bot.PlayerPawn.Value?.WeaponServices is { } weapons)
        {
            // Seule l'arme active est lâchée : rendue active juste avant (bug visuel de
            // m_hActiveWeapon sans importance, elle quitte les mains aussitôt).
            weapons.ActiveWeapon.Raw = weapon.EntityHandle.Raw;
            services.DropActivePlayerWeapon(weapon);
        }
        else if (GroundWeapons().FirstOrDefault(w => !before.Contains(w.Entity) && w.Name == target.Name) is { } fell)
            weapon = Utilities.GetEntityFromIndex<CBasePlayerWeapon>((int)fell.Entity);
        if (weapon is null)
            return false;
        _restoredWeapons.Add(weapon.Index);
        // Placée au tick suivant : le lâcher fixe encore sa position pendant ce tick.
        Server.NextFrame(() =>
        {
            if (weapon.IsValid && weapon.OwnerEntity.Value is not { IsValid: true })
                weapon.Teleport(
                    new Vector(target.Position.X, target.Position.Y, target.Position.Z),
                    new QAngle(target.Angles.X, target.Angles.Y, target.Angles.Z),
                    new Vector(0, 0, 0));
        });
        return true;
    }

    // Nettoyage avant chaque tour et à la fin : copies remises au sol encore par terre (ou
    // dans les mains du bot), armes lâchées par le bot. Les armes d'un joueur ne sont pas
    // touchées.
    private void CleanReplayGround(CCSPlayerController? bot)
    {
        var botPawn = bot is { IsValid: true } ? bot.PlayerPawn.Value : null;
        foreach (var index in _restoredWeapons)
        {
            var copy = Utilities.GetEntityFromIndex<CBasePlayerWeapon>((int)index);
            if (copy is not { IsValid: true } || !copy.DesignerName.StartsWith("weapon_", StringComparison.Ordinal))
                continue;
            var owner = copy.OwnerEntity.Value;
            if (owner is null || !owner.IsValid || (botPawn is not null && owner.Index == botPawn.Index))
                copy.Remove();
        }
        _restoredWeapons.Clear();

        if (botPawn is null)
            return;
        foreach (var entity in Utilities.GetAllEntities())
        {
            if (!entity.IsValid || !entity.DesignerName.StartsWith("weapon_", StringComparison.Ordinal))
                continue;
            var weapon = entity.As<CCSWeaponBase>();
            if (weapon.OwnerEntity.Value is not { IsValid: true } && weapon.PrevOwner.Value?.Index == botPawn.Index)
                weapon.Remove();
        }
    }

    private static float DistanceSquared(Vec3 a, Vec3 b)
    {
        var (dx, dy, dz) = (a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        return dx * dx + dy * dy + dz * dz;
    }

    // Nom d'arme à donner pour un item_pickup (« awp » → « weapon_awp ») ; null pour
    // l'équipement (armure, kit de désamorçage), sans effet sur le replay.
    private static string? ReplayPickupWeapon(string item)
    {
        if (string.IsNullOrEmpty(item) || item.StartsWith("item_", StringComparison.Ordinal))
            return null;
        if (item is "vest" or "vesthelm" or "assaultsuit" or "heavyassaultsuit" or "kevlar" or "defuser" or "cutters")
            return null;
        return item.StartsWith("weapon_", StringComparison.Ordinal) ? item : "weapon_" + item;
    }

    private void StopReplayBot(CCSPlayerController player)
    {
        _replayGeneration++;
        _replayTimer?.Kill();
        _replayTimer = null;
        if (_replay.BotSlot is { } slot)
            player.ExecuteClientCommandFromServer($"css_stopreplay {slot}");
    }

    private static void FreezeBot(CCSPlayerPawn botPawn)
    {
        botPawn.MoveType = MoveType_t.MOVETYPE_NONE;
        Schema.SetSchemaValue(botPawn.Handle, "CBaseEntity", "m_nActualMoveType", (byte)MoveType_t.MOVETYPE_NONE);
        Utilities.SetStateChanged(botPawn, "CBaseEntity", "m_MoveType");
    }

    private static float DistanceSquared(Vector a, Vector b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        var dz = a.Z - b.Z;
        return dx * dx + dy * dy + dz * dz;
    }

    // Même liste et même méthode de suppression (.Remove(), pas juste un masquage de
    // transmission) que pendant une capture — voir le commentaire sur HideEffectsForCapture
    // ci-dessus pour le détail de pourquoi .Remove() est nécessaire pour la fumée/le feu
    // déjà détonés. Ici en un seul passage immédiat (pas de boucle par tick), puisqu'il
    // s'agit d'un nettoyage ponctuel à la demande plutôt que d'un état continu.
    //
    // Un seul parcours des entités (FindAllEntitiesByDesignerName en refaisait un complet
    // par nom, 8 en tout) : `.clearnades` a pris 458 ms une fois, et appelé pendant le
    // traitement de la commande chat, le moteur a déconnecté le joueur pour dépassement
    // du budget CPU de ses messages (NETWORK_DISCONNECT_OVERFLOW). D'où aussi l'appel
    // différé par Server.NextFrame côté `.clearnades`.
    private static readonly HashSet<string> EffectDesignerNameSet = new(EffectDesignerNames);

    private static void RemoveAllGrenadeEffects()
    {
        foreach (var entity in Utilities.GetAllEntities())
        {
            if (entity.IsValid && EffectDesignerNameSet.Contains(entity.DesignerName))
                entity.Remove();
        }
    }

    private static void ClearGrenadesTimed()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        RemoveAllGrenadeEffects();
        Console.WriteLine($"[LineupCapturePlugin] .clearnades : {watch.ElapsedMilliseconds} ms");
    }

    public override void Unload(bool hotReload)
    {
        _server?.Stop();
    }
}
