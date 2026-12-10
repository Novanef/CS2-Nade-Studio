"""Point d'entrée de l'application — fenêtre principale ; la création en jeu passe par le
menu radio et le HUD affichés par le plugin (voir core/hud.py).

Voir docs/architecture-technique-lineups.md pour la vue d'ensemble des composants.
"""

from __future__ import annotations

import json
import os
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import webview

from core import api_base, hud, plugin_client, storage
from core.api_base import BrowseApi
from core.capture import CaptureSession, new_lineup_dict, updated_lineup_fields
from core.impact import ImpactTracker
from core.models import Lineup
from core.plugin_client import PluginUnavailableError
from core.spawns import SpawnCycler, lineups_at_spawn

APP_DIR = Path(__file__).resolve().parent
REPO_ROOT = APP_DIR.parent


def _load_env_file(path: Path) -> None:
    """Charge un fichier .env minimal (KEY=VALUE par ligne, # pour les commentaires) dans
    os.environ, sans dépendance externe (python-dotenv) pour un unique fichier à la racine
    du repo — voir .env. N'écrase jamais une variable déjà présente dans l'environnement."""
    if not path.is_file():
        return
    for line in path.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if not line or line.startswith("#") or "=" not in line:
            continue
        key, _, value = line.partition("=")
        os.environ.setdefault(key.strip(), value.strip())


_load_env_file(REPO_ROOT / ".env")

capture_session = CaptureSession()
# Point d'impact (voir core/impact.py) : armé après une capture (draft) ou après un test /
# une navigation vers un lineup sans impact, sondé par _poll_impact_loop().
impact_tracker = ImpactTracker()
IMPACT_POLL_INTERVAL_SECONDS = 0.5
main_window: webview.Window | None = None

# Valeur HideHUD d'origine pendant que le HUD est masqué manuellement (bouton
# "Masquer le HUD"), None sinon — voir Api.toggle_hud(). Timing d'application côté
# client jugé trop imprévisible pour être déclenché automatiquement à chaque
# capture (voir CLAUDE.md), donc ce bouton permet de le tester à la main.
_hud_hidden_original: dict | None = None

# Arrête les threads de sondage du plugin (carte serveur, impact, menu radio).
_stop_polling = threading.Event()
SERVER_POLL_INTERVAL_SECONDS = 1.5

# Dernière map serveur connue, relevée par le même thread de polling — poussée à la
# fenêtre principale (badge #serverMapBadge) uniquement quand elle change, voir
# _poll_server_map().
_server_map_name: str | None = None

# Lineup actuellement consulté dans la fenêtre principale, synchronisé depuis le JS
# (Api.set_active_lineup) — utilisé par « Tester le lineup » (menu_test) pour téléporter vers ce
# lineup quand aucune capture n'est en cours.
_active_lineup_id: str | None = None

# mapId attendu par le dernier mismatch de map détecté dans _teleport_to_lineup —
# permet à « Carte du lineup » (menu_fix_map) de changer la map sans repasser par le clavier
# pour retaper son nom (voir aussi la commande chat .changelevel côté plugin).
_pending_map_fix: str | None = None

# Page Spawns du menu radio : spawn courant (camp, spawn, lineup choisi) et rang du lineup
# parmi ceux du spawn (« 1 / 2 » sur la carte du lineup du HUD), None hors de ce parcours.
_spawn_cycler = SpawnCycler()
_spawn_lineup_rank: tuple[int, int] | None = None


class Api(BrowseApi):
    def get_mode(self) -> str:
        return "full"

    def set_active_lineup(self, lineup_id: str | None) -> None:
        """Synchronise le lineup actuellement consulté dans l'UI — « Tester le lineup » (menu_test)
        téléporte vers ce lineup quand aucune capture n'est en cours."""
        global _active_lineup_id, _spawn_lineup_rank
        if lineup_id != _active_lineup_id:
            _spawn_lineup_rank = None  # sélection changée dans l'app : plus le lineup du spawn
        _active_lineup_id = lineup_id

    # --- Capture via plugin (Phase 5) ---

    def start_capture(
        self,
        mapId,
        side,
        grenadeType,
        spotName,
        notes="",
        movement="stand",
        clickType="left",
        crouch=False,
        category="standard",
        spawnPoint=None,
    ) -> dict:
        draft = capture_session.start(
            mapId=mapId,
            side=side,
            grenadeType=grenadeType,
            spotName=spotName,
            notes=notes,
            movement=movement,
            clickType=clickType,
            crouch=crouch,
            category=category,
            spawnPoint=spawnPoint,
        )
        # start() est rappelé à chaque champ modifié du formulaire et ne garde le
        # waypoint (donc l'impact en cours de suivi) que si carte/camp/spawn sont
        # inchangés — sinon il n'y a plus rien à quoi rattacher un impact.
        if draft.waypoint is None:
            impact_tracker.disarm()
        else:
            impact_tracker.update_draft_grenade_type(grenadeType)
        set_status("ready")
        return self._draft_view(draft)

    def start_edit_capture(self, lineup_id: str) -> dict:
        """Réutilise le formulaire de création en mode édition (bouton Éditer) —
        pré-remplit le draft avec les données du lineup existant."""
        lineup = storage.get_lineup(lineup_id)
        if lineup is None:
            return {"status": "error", "message": "Lineup introuvable."}
        capture_session.start_edit(lineup)
        impact_tracker.disarm()  # réarmé par une recapture
        set_status("ready")
        return {"status": "started"}

    def update_capture_fields(
        self,
        mapId,
        side,
        grenadeType,
        spotName,
        notes,
        movement,
        clickType,
        crouch,
        category,
        spawnPoint,
    ) -> dict:
        draft = capture_session.draft
        # En édition d'un lineup "instant", choisir un spawn déjà capturé par un
        # autre lineup du même groupe bascule l'édition sur ce lineup-là (affiche
        # sa capture existante) plutôt que d'effacer le waypoint courant — voir
        # CaptureSession.update_fields pour le cas d'un spawn encore vide.
        if (
            draft is not None
            and draft.editingLineupId is not None
            and category == "instant"
            and spawnPoint is not None
            and spawnPoint != draft.spawnPoint
        ):
            sibling = storage.find_lineup_by_spawn(
                mapId=mapId, side=side, category="instant", spotName=spotName, spawnPoint=spawnPoint
            )
            if sibling is not None and sibling.id != draft.editingLineupId:
                capture_session.start_edit(sibling)
                impact_tracker.disarm()
                set_status("ready")
                return self._draft_view(capture_session.draft)

        draft = capture_session.update_fields(
            mapId=mapId,
            side=side,
            grenadeType=grenadeType,
            spotName=spotName,
            notes=notes,
            movement=movement,
            clickType=clickType,
            crouch=crouch,
            category=category,
            spawnPoint=spawnPoint,
        )
        if draft.waypoint is None:
            impact_tracker.disarm()
        else:
            impact_tracker.update_draft_grenade_type(grenadeType)
        return self._draft_view(draft)

    def teleport_to_spawn(self, spawnpoint_id: str) -> dict:
        spawnpoint = storage.get_spawnpoint(spawnpoint_id)
        if spawnpoint is None:
            return {"status": "error", "message": "Spawn introuvable."}

        try:
            server_map = plugin_client.get_map_name()
        except PluginUnavailableError:
            return {"status": "error", "message": "Plugin inaccessible."}
        expected_map = f"de_{spawnpoint.mapId}"
        if server_map != expected_map:
            return {
                "status": "error",
                "message": f"Le serveur est sur {server_map or '?'}, pas {expected_map} — change de carte avant de te téléporter.",
                "expectedMapId": spawnpoint.mapId,
            }

        try:
            positions = plugin_client.get_player_positions()
            if any(p.get("isBot") for p in positions):
                # bot_kick sans argument vire tous les bots d'un coup (comportement
                # standard du moteur Source) — un bot resté sur un spawn ferait
                # atterrir le joueur sur lui à la téléportation.
                plugin_client.run_command("bot_kick")
        except PluginUnavailableError:
            return {"status": "error", "message": "Plugin inaccessible."}

        try:
            current = plugin_client.get_position()
        except PluginUnavailableError:
            return {"status": "error", "message": "Plugin inaccessible."}
        if current is None:
            return {"status": "error", "message": "Aucun joueur trouvé sur le serveur."}

        ok = plugin_client.teleport(
            x=spawnpoint.position.x,
            y=spawnpoint.position.y,
            z=spawnpoint.position.z,
            pitch=current["pitch"],
            yaw=current["yaw"],
        )
        return {"status": "ok" if ok else "error"}

    def change_server_map(self, map_id: str) -> dict:
        """Recharge le serveur sur `map_id` (bouton "Changer de map" affiché en cas de
        mismatch). Ne bloque pas jusqu'à ce que la carte soit chargée — le changelevel
        prend plusieurs secondes côté serveur, c'est à l'appelant de retenter la
        téléportation une fois prêt."""
        try:
            plugin_client.change_map(map_id)
        except PluginUnavailableError:
            return {"status": "error", "message": "Plugin inaccessible."}
        return {"status": "ok"}

    def get_server_map_name(self) -> str | None:
        try:
            return plugin_client.get_map_name()
        except PluginUnavailableError:
            return None

    def cancel_capture(self) -> dict:
        capture_session.cancel()
        impact_tracker.disarm()
        set_status("idle")
        return {"status": "cancelled"}

    @staticmethod
    def _draft_view(draft) -> dict | None:
        if draft is None:
            return None
        return {
            "mapId": draft.mapId,
            "side": draft.side,
            "grenadeType": draft.grenadeType,
            "spotName": draft.spotName,
            "notes": draft.notes,
            "movement": draft.movement,
            "clickType": draft.clickType,
            "crouch": draft.crouch,
            "category": draft.category,
            "spawnPoint": draft.spawnPoint,
            "waypoint": draft.waypoint.to_dict() if draft.waypoint else None,
            "editingLineupId": draft.editingLineupId,
            "landingPosition": draft.landingPosition.to_dict() if draft.landingPosition else None,
        }

    def get_capture_draft(self) -> dict | None:
        return self._draft_view(capture_session.draft)

    def save_capture(self) -> dict:
        draft = capture_session.draft
        if draft is None or draft.waypoint is None:
            return {"status": "error", "message": "Aucun waypoint capturé à sauvegarder."}
        if not draft.spotName.strip():
            return {"status": "error", "message": "Le nom du spot est requis."}

        if draft.editingLineupId is not None:
            updated = storage.update_lineup(draft.editingLineupId, **updated_lineup_fields(draft))
            capture_session.cancel()
            impact_tracker.disarm()
            set_status("idle")
            if updated is None:
                return {"status": "error", "message": "Lineup introuvable (supprimé entre-temps ?)."}
            return {"status": "saved", "lineup": self._lineup_view(updated)}

        lineup_dict = new_lineup_dict(draft, source="plugin_capture")
        storage.add_lineup(Lineup.from_dict(lineup_dict))
        capture_session.cancel()
        impact_tracker.disarm()
        set_status("idle")
        return {"status": "saved", "lineup": lineup_dict}

    # --- Bascule HUD manuelle (test du timing d'application, voir CLAUDE.md) ---

    def toggle_hud(self) -> dict:
        global _hud_hidden_original

        if _hud_hidden_original is not None:
            try:
                plugin_client.restore_capture(_hud_hidden_original)
            except PluginUnavailableError:
                return {"status": "error", "message": "Plugin inaccessible"}
            _hud_hidden_original = None
            return {"status": "shown"}

        try:
            original = plugin_client.prepare_capture()
        except PluginUnavailableError:
            return {"status": "error", "message": "Plugin inaccessible"}
        if original is None:
            return {"status": "no_player", "message": "Aucun joueur trouvé sur le serveur"}

        _hud_hidden_original = original
        return {"status": "hidden"}


# Envoi au HUD en jeu sur un seul thread : jamais bloquant pour le raccourci ou l'action
# du menu qui change l'état, et les états arrivent dans l'ordre où ils ont été émis.
_hud_sender = ThreadPoolExecutor(max_workers=1, thread_name_prefix="hud-status")
MENU_POLL_INTERVAL_SECONDS = 0.15


def set_status(state: str, message: str = "") -> None:
    """État de l'app (capture, test, navigation…) affiché par le HUD en jeu."""
    _hud_sender.submit(_push_hud_status, state, message)


def _hud_lineup() -> hud.LineupSummary:
    """Lineup affiché sur la carte du HUD : celui en cours de création, sinon le lineup
    sélectionné (ou atteint par lineup précédent/suivant)."""
    if capture_session.draft is not None:
        return hud.draft_summary(capture_session.draft)
    if _active_lineup_id is not None:
        lineup = storage.get_lineup(_active_lineup_id)
        if lineup is not None:
            summary = hud.lineup_summary(lineup)
            if _spawn_lineup_rank is not None and _spawn_lineup_rank[1] > 1:
                rank, count = _spawn_lineup_rank
                summary = summary._replace(throw=f"{summary.throw} · {rank} / {count}")
            return summary
    return hud.LineupSummary("", "", "")


def _push_hud_status(state: str, message: str) -> None:
    try:
        lineup = _hud_lineup()
        plugin_client.set_hud_status(state, hud.status_text(state, message), lineup.name, lineup.throw, lineup.grenade)
    except Exception:
        pass  # plugin absent ou serveur arrêté : le HUD n'existe pas non plus


def _poll_menu_actions_loop() -> None:
    """Exécute les actions du menu radio en jeu destinées à l'app (voir core/hud.py) avec
    capture, test, lineup précédent/suivant, carte du lineup."""
    poller = hud.MenuActionPoller(plugin_client.get_menu_actions, {
        "capture": menu_capture,
        "test": menu_test,
        "previous": lambda: menu_navigate(-1),
        "next": lambda: menu_navigate(1),
        "fixmap": menu_fix_map,
        "spawn-t-next": lambda: menu_spawn("spawn-t-next"),
        "spawn-ct-next": lambda: menu_spawn("spawn-ct-next"),
        "spawn-lineup-next": lambda: menu_spawn("spawn-lineup-next"),
        "spawn-previous": lambda: menu_spawn("spawn-previous"),
    })
    while not _stop_polling.is_set():
        try:
            poller.poll_once()
        except Exception:
            pass  # plugin pas encore joignable : on réessaie au tour suivant
        _stop_polling.wait(MENU_POLL_INTERVAL_SECONDS)


def menu_capture() -> None:
    set_status("capturing")
    try:
        result = capture_session.capture_now()
    except PluginUnavailableError:
        set_status("error", "Plugin inaccessible")
        return

    if result["status"] == "captured":
        _arm_impact_for_draft()
        set_status("captured")
    elif result["status"] == "no_player":
        set_status("error", "Aucun joueur trouvé sur le serveur")
    else:
        set_status("error", "Aucun lineup en cours de création")

    if main_window is not None:
        try:
            main_window.evaluate_js("window.onCaptureUpdated && window.onCaptureUpdated()")
        except Exception:
            pass


def _current_detonation_sequence() -> int:
    """Seuil à l'armement du suivi d'impact : seules les détonations postérieures
    comptent (un lancer fait avant la capture ou le test ne doit jamais devenir l'impact)."""
    try:
        detonation = plugin_client.get_last_detonation()
    except PluginUnavailableError:
        return 0
    return detonation["sequence"] if detonation else 0


def _arm_impact_for_draft() -> None:
    draft = capture_session.draft
    if draft is None:
        return
    impact_tracker.arm_for_draft(draft.grenadeType, _current_detonation_sequence())


def _arm_impact_for_lineup(lineup_id: str) -> bool:
    """Après un test / une navigation : n'arme que si le lineup n'a pas encore
    d'impact — un impact existant ne change que par une recapture en édition."""
    lineup = storage.get_lineup(lineup_id)
    if lineup is None:
        return False
    return impact_tracker.arm_for_lineup(
        lineup.id,
        lineup.grenadeType,
        has_landing=lineup.landingPosition is not None,
        baseline_sequence=_current_detonation_sequence(),
    )


def _notify_main_window(js: str) -> None:
    if main_window is None:
        return
    try:
        main_window.evaluate_js(js)
    except Exception:
        pass


def _poll_impact_once():
    """Un tour de sondage : applique la dernière détonation si elle devient un
    point d'impact. Renvoie l'ImpactAction appliquée, ou None."""
    if not impact_tracker.is_armed:
        return None
    try:
        detonation = plugin_client.get_last_detonation()
    except PluginUnavailableError:
        return None

    action = impact_tracker.on_detonation(detonation)
    if action is None:
        return None

    if action.target == "draft":
        if capture_session.draft is None:
            return None
        capture_session.draft.landingPosition = action.position
        _notify_main_window("window.onCaptureUpdated && window.onCaptureUpdated()")
    else:
        storage.update_lineup(action.lineup_id, landingPosition=action.position)
        _notify_main_window("window.onLibraryChanged && window.onLibraryChanged()")
    set_status("captured", "Impact enregistré")
    return action


def _poll_impact_loop() -> None:
    while not _stop_polling.is_set():
        try:
            _poll_impact_once()
        except Exception:
            # Une erreur transitoire (fichier verrouillé...) ne doit jamais tuer ce
            # thread démon pour le reste de la session.
            pass
        _stop_polling.wait(IMPACT_POLL_INTERVAL_SECONDS)


def _teleport_to_lineup(lineup_id: str) -> dict:
    """Téléporte vers le point de lancer d'un lineup enregistré de la bibliothèque
    (par opposition à test_now(), qui teste le draft de capture en cours). Reprend
    la vérification de carte + kick des bots de Api.teleport_to_spawn — sans ça, un
    mauvais mapping silencieux ou un atterrissage sur un bot serait pire que le code
    en plus."""
    lineup = storage.get_lineup(lineup_id)
    if lineup is None:
        return {"status": "error", "message": "Lineup introuvable."}
    wp = lineup.throw_waypoint
    if wp is None:
        return {"status": "error", "message": "Ce lineup n'a pas de point de lancer."}

    try:
        server_map = plugin_client.get_map_name()
    except PluginUnavailableError:
        return {"status": "error", "message": "Plugin inaccessible."}
    global _pending_map_fix
    expected_map = f"de_{lineup.mapId}"
    if server_map != expected_map:
        _pending_map_fix = lineup.mapId
        # Message affiché sur la ligne d'état du HUD en jeu —
        # doit rester court (largeur du panneau).
        # Correction : « Carte du lineup » (page Practice du menu) ou .changelevel.
        return {
            "status": "error",
            "message": f"Mauvaise map ({server_map or '?'})",
        }

    try:
        positions = plugin_client.get_player_positions()
        if any(p.get("isBot") for p in positions):
            plugin_client.run_command("bot_kick")
    except PluginUnavailableError:
        return {"status": "error", "message": "Plugin inaccessible."}

    ok = plugin_client.teleport(
        x=wp.position.x,
        y=wp.position.y,
        z=wp.position.z,
        pitch=wp.viewAngle.pitch,
        yaw=wp.viewAngle.yaw,
    )
    if ok:
        _pending_map_fix = None
    return {"status": "ok" if ok else "error"}


def menu_test() -> None:
    if capture_session.draft is not None and capture_session.draft.waypoint is not None:
        try:
            result = capture_session.test_now()
        except PluginUnavailableError:
            set_status("error", "Plugin inaccessible")
            return

        if result["status"] == "teleported":
            set_status("captured", "Téléporté au point de lancer")
        else:
            set_status("error", "Aucun waypoint capturé")
        return

    if _active_lineup_id is None:
        set_status("error", "Aucun lineup sélectionné")
        return

    result = _teleport_to_lineup(_active_lineup_id)
    if result["status"] == "ok":
        _arm_impact_for_lineup(_active_lineup_id)
        set_status("captured", "Téléporté au lineup")
    else:
        set_status("error", result.get("message", "Erreur"))


def menu_navigate(delta: int) -> None:
    """Lineup suivant/précédent (menu radio, page Lineups) — passe au lineup suivant/précédent de la liste affichée dans
    la fenêtre principale (filtres et recherche actuels, un pas par spawn capturé
    pour un spot instant — voir selectAdjacentLineup dans main.js) et s'y téléporte.
    La sélection vit côté JS : on lui demande de l'avancer, elle renvoie le lineup
    choisi."""
    if main_window is None:
        return
    try:
        picked = main_window.evaluate_js(f"window.selectAdjacentLineup && window.selectAdjacentLineup({int(delta)})")
    except Exception:
        picked = None
    if not picked or not picked.get("id"):
        set_status("error", "Aucun lineup dans la liste")
        return

    global _active_lineup_id, _spawn_lineup_rank
    _active_lineup_id = picked["id"]
    _spawn_lineup_rank = None
    result = _teleport_to_lineup(picked["id"])
    if result["status"] == "ok":
        _arm_impact_for_lineup(picked["id"])
        set_status("captured", picked.get("spotName") or "Téléporté au lineup")
    else:
        set_status("error", result.get("message", "Erreur"))


def menu_fix_map() -> None:
    """Carte du lineup (menu radio, page Practice) — bascule le serveur sur la carte voulue dans l'app, sans ouvrir le chat
    (voir aussi la commande .changelevel côté plugin, pour une map arbitraire) :
    la map attendue par le dernier mismatch détecté par _teleport_to_lineup en
    priorité, sinon celle du lineup sélectionné, sinon la carte affichée."""
    global _pending_map_fix
    map_id = _pending_map_fix or _selected_map_id()
    if map_id is None:
        set_status("error", "Aucune carte sélectionnée")
        return

    try:
        current_map = plugin_client.get_map_name()
    except PluginUnavailableError:
        current_map = None  # vérification facultative : on tente quand même le changement
    if current_map == f"de_{map_id}":
        _pending_map_fix = None
        set_status("captured", f"Déjà sur de_{map_id}")
        return

    try:
        plugin_client.change_map(map_id)
    except PluginUnavailableError:
        set_status("error", "Plugin inaccessible")
        return

    _pending_map_fix = None
    set_status("captured", f"Chargement de_{map_id}…")


def menu_spawn(action: str) -> None:
    """Page Spawns du menu radio : spawn T/CT suivant, spawn précédent (camp courant),
    lineup suivant du spawn courant. Téléporte avec l'angle d'apparition du jeu, retire
    les bots (comme Api.teleport_to_spawn : un bot sur le spawn ferait atterrir le joueur
    dessus) et sélectionne dans l'app le lineup instant qui part de ce spawn."""
    try:
        server_map = plugin_client.get_map_name() or ""
    except PluginUnavailableError:
        set_status("error", "Plugin inaccessible")
        return
    map_id = server_map[3:] if server_map.startswith("de_") else server_map

    if action == "spawn-lineup-next":
        if _spawn_cycler.spawn_id is None:
            set_status("error", "Choisis d'abord un spawn (5 ou 6)")
            return
        at_spawn = lineups_at_spawn(_spawn_cycler.spawn_id, storage.list_lineups(mapId=map_id))
        _show_spawn_lineup(_spawn_cycler.next_lineup(at_spawn), map_id)
        return

    if action == "spawn-previous":
        if _spawn_cycler.side is None:
            set_status("error", "Choisis d'abord un spawn (5 ou 6)")
            return
        side = _spawn_cycler.side
        spawn = _spawn_cycler.previous_spawn(storage.list_spawnpoints(map_id, side))
    else:
        side = "T" if action == "spawn-t-next" else "CT"
        spawn = _spawn_cycler.next_spawn(side, storage.list_spawnpoints(map_id, side))
    if spawn is None:
        set_status("error", f"Aucun spawn {side} connu sur {server_map or '?'}")
        return

    try:
        if any(p.get("isBot") for p in plugin_client.get_player_positions()):
            plugin_client.run_command("bot_kick")
        result = plugin_client.teleport_to_spawn(spawn.position.x, spawn.position.y, spawn.position.z)
    except PluginUnavailableError:
        set_status("error", "Plugin inaccessible")
        return
    if not result["success"]:
        set_status("error", "Aucun joueur trouvé sur le serveur")
        return

    at_spawn = lineups_at_spawn(spawn.id, storage.list_lineups(mapId=map_id))
    _show_spawn_lineup(_spawn_cycler.current_lineup(at_spawn), map_id)


def _show_spawn_lineup(current: tuple[Lineup, int, int] | None, map_id: str) -> None:
    """Sélectionne dans l'app le lineup du spawn courant (ou rien) et met à jour le HUD."""
    global _active_lineup_id, _spawn_lineup_rank
    rank, count = _spawn_cycler.position(storage.list_spawnpoints(map_id, _spawn_cycler.side)) or (0, 0)
    status = f"Spawn {_spawn_cycler.side} {rank} / {count}"
    if current is None:
        _active_lineup_id = None
        _spawn_lineup_rank = None
        set_status("captured", f"{status} · aucun lineup")
        return
    lineup, lineup_rank, lineup_count = current
    _active_lineup_id = lineup.id
    _spawn_lineup_rank = (lineup_rank, lineup_count)
    if main_window is not None:
        try:
            main_window.evaluate_js(f"window.showLineup && window.showLineup({json.dumps(lineup.id)})")
        except Exception:
            pass
    set_status("captured", status)


def _on_server_map_changed(map_name: str | None) -> None:
    """Carte du serveur changée : nouveau parcours des spawns, et la fenêtre principale
    suit la carte (badge + filtre de carte, voir onServerMapChanged dans main.js)."""
    global _spawn_lineup_rank
    _spawn_cycler.reset()
    _spawn_lineup_rank = None
    if main_window is not None:
        try:
            main_window.evaluate_js(f"window.onServerMapChanged && window.onServerMapChanged({json.dumps(map_name)})")
        except Exception:
            pass


def _selected_map_id() -> str | None:
    """Carte choisie dans la fenêtre principale : celle du lineup sélectionné, sinon
    le filtre de carte affiché (cas d'une carte sans aucun lineup)."""
    if _active_lineup_id is not None:
        lineup = storage.get_lineup(_active_lineup_id)
        if lineup is not None:
            return lineup.mapId
    if main_window is None:
        return None
    try:
        return main_window.evaluate_js("state.filters.mapId") or None
    except Exception:
        return None


def _poll_server_map() -> None:
    """Relève la carte du serveur (joueur connecté) et la pousse au badge de la
    fenêtre principale quand elle change. Thread démon : `evaluate_js` peut être
    appelé depuis un autre thread que celui de la GUI."""
    global _server_map_name
    while not _stop_polling.is_set():
        connected = plugin_client.is_player_connected()
        try:
            map_name = plugin_client.get_map_name() if connected else None
        except PluginUnavailableError:
            map_name = None
        if map_name != _server_map_name:
            _server_map_name = map_name
            _on_server_map_changed(map_name)

        _stop_polling.wait(SERVER_POLL_INTERVAL_SECONDS)


_UI_WATCH_EXTENSIONS = {".html", ".js", ".css"}


def _ui_file_mtimes(root: Path) -> dict[Path, float]:
    mtimes: dict[Path, float] = {}
    for p in root.rglob("*"):
        if p.suffix not in _UI_WATCH_EXTENSIONS:
            continue
        try:
            mtimes[p] = p.stat().st_mtime
        except OSError:
            # Fichier supprimé/verrouillé (éditeur, antivirus...) entre le listing et le
            # stat() — ignoré pour ce tour plutôt que de laisser l'exception remonter :
            # non catchée ici, elle tuerait silencieusement ce thread daemon pour le
            # reste de la session (aucune erreur visible, juste plus aucun rechargement).
            continue
    return mtimes


def _watch_ui_and_reload(window: webview.Window, index_path: Path, poll_interval: float = 0.5) -> None:
    """Recharge `window` dès qu'un fichier HTML/JS/CSS sous le dossier de `index_path`
    est modifié — évite de relancer l'app à chaque changement d'UI en développement.
    Activé uniquement si NADE_STUDIO_HOT_RELOAD=1 (voir main()) : un rechargement complet
    réinitialise l'état JS de la fenêtre, ce qu'on ne veut jamais pendant une vraie
    session de capture."""
    root = index_path.parent
    last_mtimes = _ui_file_mtimes(root)
    while True:
        time.sleep(poll_interval)
        try:
            current_mtimes = _ui_file_mtimes(root)
            if current_mtimes != last_mtimes:
                last_mtimes = current_mtimes
                window.load_url(str(index_path))
        except Exception:
            # Idem : une erreur transitoire (fenêtre pas encore prête, etc.) ne doit
            # jamais arrêter la veille pour le reste de la session.
            pass


def main() -> None:
    global main_window

    api = Api()
    main_window_index = APP_DIR / "ui" / "main_window" / "index.html"
    main_window = webview.create_window(
        "CS2 Nade Studio",
        str(main_window_index),
        js_api=api,
        width=1000,
        height=720,
    )
    api_base.set_main_window(main_window)

    def _start_background_threads() -> None:
        threading.Thread(target=_poll_server_map, daemon=True).start()
        threading.Thread(target=_poll_impact_loop, daemon=True).start()
        threading.Thread(target=_poll_menu_actions_loop, daemon=True).start()
        if os.environ.get("NADE_STUDIO_HOT_RELOAD") == "1":
            threading.Thread(
                target=_watch_ui_and_reload, args=(main_window, main_window_index), daemon=True
            ).start()

    # Démarré via func= plutôt qu'avant webview.start() : les fenêtres natives ne sont
    # créées qu'au démarrage de la boucle webview, appeler .show()/.hide() avant (même
    # depuis un thread séparé lancé trop tôt) lève WebViewException("Main window failed
    # to start").
    webview.start(_start_background_threads, debug=False)


if __name__ == "__main__":
    main()
