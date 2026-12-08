"""HUD en jeu (affiché par le plugin, voir hud-addon/ et plugin/LineupCapturePlugin/HudLayout.cs) :
ce que l'app y montre de son état, et exécution des actions de son menu radio.

Le menu radio paginé du plugin met en file les actions qui concernent l'app (capture,
test, lineup précédent/suivant, carte du lineup) ; l'app les lit par GET /menu/actions
(MenuActionPoller) et renvoie son état par POST /hud/status."""

from collections.abc import Callable
from typing import NamedTuple

from core.capture import CaptureDraft
from core.models import ClickType, Lineup, Movement, derive_throw_label

# Textes de l'ancienne petite fenêtre de l'app (overlay, retirée), la capture se faisant
# par la touche 5 du menu radio (page Lineups).
STATUS_TEXT = {
    "idle": "Aucune capture en cours",
    "ready": "Prêt à capturer (touche 5)",
    "capturing": "Capture en cours…",
    "captured": "Position capturée ✓",
    "error": "Erreur",
}

CLICK_LABEL = {"left": "clic gauche", "right": "clic droit", "middle": "clic milieu"}


def status_text(state: str, message: str) -> str:
    return message or STATUS_TEXT.get(state, state)


class LineupSummary(NamedTuple):
    """Carte du lineup du HUD : nom, description du lancer, type de grenade (icône)."""

    name: str
    throw: str
    grenade: str


def _throw_description(movement: Movement, click_type: ClickType | None, crouch: bool) -> str:
    """« Accroupi · Jumpthrow · clic droit » : libellé du lancer de l'app (même règle que
    Lineup.throw_label) complété du clic."""
    parts = ["Accroupi"] if crouch else []
    parts.append(derive_throw_label(movement, click_type or "left"))
    if click_type in CLICK_LABEL:
        parts.append(CLICK_LABEL[click_type])
    return " · ".join(parts)


def draft_summary(draft: CaptureDraft) -> LineupSummary:
    """Lineup en cours de création (formulaire de l'app)."""
    return LineupSummary(
        draft.spotName or "Nouveau lineup",
        _throw_description(draft.movement, draft.clickType, draft.crouch),
        draft.grenadeType,
    )


def lineup_summary(lineup: Lineup) -> LineupSummary:
    """Lineup de la bibliothèque (sélectionné ou atteint par navigation)."""
    wp = lineup.throw_waypoint
    throw = _throw_description(wp.movement, wp.clickType, wp.crouch) if wp is not None else ""
    return LineupSummary(lineup.spotName, throw, lineup.grenadeType)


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
