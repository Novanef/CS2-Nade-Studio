"""Suivi du point d'impact d'un lineup — logique pure, sans accès réseau ni disque.

Le plugin expose la dernière détonation de grenade du joueur humain avec un numéro
de séquence croissant (GET /grenades/last-detonation). main.py sonde cette route et
passe chaque résultat à ImpactTracker.on_detonation(), qui décide s'il devient :
- le point d'impact du draft de création en cours (armé après une capture — reste
  armé jusqu'à la sauvegarde/l'annulation, le dernier lancer l'emporte) ;
- le point d'impact d'un lineup de la bibliothèque qui n'en a pas encore (armé après
  un test — désarmé dès le premier impact enregistré, jamais d'écrasement).
"""

from __future__ import annotations

from dataclasses import dataclass
from typing import Literal

from core.models import Position

ImpactTarget = Literal["draft", "lineup"]


@dataclass
class ImpactAction:
    target: ImpactTarget
    position: Position
    lineup_id: str | None = None


class ImpactTracker:
    def __init__(self) -> None:
        self._mode: ImpactTarget | None = None
        self._grenade_type: str | None = None
        self._lineup_id: str | None = None
        self._baseline = 0

    @property
    def is_armed(self) -> bool:
        return self._mode is not None

    @property
    def mode(self) -> ImpactTarget | None:
        return self._mode

    def arm_for_draft(self, grenade_type: str, baseline_sequence: int) -> None:
        self._mode = "draft"
        self._grenade_type = grenade_type
        self._lineup_id = None
        self._baseline = baseline_sequence

    def update_draft_grenade_type(self, grenade_type: str) -> None:
        """Le type de grenade du formulaire peut changer après la capture."""
        if self._mode == "draft":
            self._grenade_type = grenade_type

    def arm_for_lineup(self, lineup_id: str, grenade_type: str, has_landing: bool, baseline_sequence: int) -> bool:
        """Renvoie False (sans rien armer) si le lineup a déjà un impact, ou si une
        création est en cours — son impact ne doit pas être détourné par un test."""
        if has_landing or self._mode == "draft":
            return False
        self._mode = "lineup"
        self._grenade_type = grenade_type
        self._lineup_id = lineup_id
        self._baseline = baseline_sequence
        return True

    def disarm(self) -> None:
        self._mode = None
        self._grenade_type = None
        self._lineup_id = None

    def on_detonation(self, detonation: dict | None) -> ImpactAction | None:
        if self._mode is None or detonation is None:
            return None
        sequence = detonation["sequence"]
        if sequence <= self._baseline:
            return None
        # Toute détonation plus récente fait avancer le seuil, même ignorée (mauvais
        # type) : le même résultat est renvoyé à chaque sondage tant qu'aucune autre
        # grenade n'explose, il ne doit être examiné qu'une fois.
        self._baseline = sequence
        if detonation["grenadeType"] != self._grenade_type:
            return None

        position = Position(x=detonation["x"], y=detonation["y"], z=detonation["z"])
        action = ImpactAction(target=self._mode, position=position, lineup_id=self._lineup_id)
        if self._mode == "lineup":
            self.disarm()
        return action
