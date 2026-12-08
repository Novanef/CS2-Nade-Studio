"""HUD en jeu (affiché par le plugin, voir hud-addon/ et plugin/LineupCapturePlugin/HudLayout.cs) :
ce que l'app y montre de son état, et exécution des actions de son menu radio.

Le menu radio paginé du plugin met en file les actions qui concernent l'app (capture,
test, lineup précédent/suivant, carte du lineup) ; l'app les lit par GET /menu/actions
(MenuActionPoller) et renvoie son état par POST /hud/status, à la place de la petite
fenêtre overlay."""

from collections.abc import Callable

from core.capture import CaptureDraft
from core.models import Lineup

# Repris de ui/overlay/overlay.js (STATUS_TEXT), la capture se faisant désormais par la
# touche 5 du menu radio (page Lineups) plutôt que par F9.
STATUS_TEXT = {
    "idle": "Aucune capture en cours",
    "ready": "Prêt à capturer (touche 5)",
    "capturing": "Capture en cours…",
    "captured": "Position capturée ✓",
    "error": "Erreur",
}

GRENADE_LABEL = {"smoke": "Smoke", "flash": "Flash", "he": "HE", "molotov": "Molotov", "decoy": "Decoy"}


def status_text(state: str, message: str) -> str:
    return message or STATUS_TEXT.get(state, state)


def draft_summary(draft: CaptureDraft) -> tuple[str, str]:
    """(nom, détail) du lineup en cours de création, pour la carte du lineup du HUD."""
    grenade = GRENADE_LABEL.get(draft.grenadeType, draft.grenadeType)
    progress = "position capturée" if draft.waypoint is not None else "à capturer"
    return draft.spotName or "Nouveau lineup", f"{grenade} · {progress}"


def lineup_summary(lineup: Lineup) -> tuple[str, str]:
    """(nom, détail) d'un lineup de la bibliothèque (sélectionné ou atteint par navigation)."""
    grenade = GRENADE_LABEL.get(lineup.grenadeType, lineup.grenadeType)
    count = len(lineup.waypoints)
    return lineup.spotName, f"{grenade} · {count} waypoint{'s' if count > 1 else ''}"


class MenuActionPoller:
    """Exécute les actions du menu radio destinées à l'app.

    `fetch(after)` renvoie `(last, actions)` comme plugin_client.get_menu_actions ;
    `handlers` associe chaque action à sa fonction. Le premier passage se cale sur le
    dernier numéro sans rien exécuter : une action restée en file avant le démarrage de
    l'app (ou d'une session précédente) ne doit pas se déclencher toute seule."""

    def __init__(self, fetch: Callable[[int], tuple[int, list[dict]]], handlers: dict[str, Callable[[], None]]):
        self._fetch = fetch
        self._handlers = handlers
        self._last: int | None = None

    def poll_once(self) -> None:
        last, actions = self._fetch(self._last or 0)
        # Premier passage, ou numérotation repartie de zéro (serveur, donc plugin,
        # redémarré) : on se cale sans rien exécuter.
        if self._last is None or last < self._last:
            self._last = last
            return
        for action in actions:
            self._last = max(self._last, action["seq"])
            handler = self._handlers.get(action["action"])
            if handler is not None:
                handler()
        self._last = max(self._last, last)
