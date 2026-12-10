"""Parcours des spawns et des lineups instant depuis le menu radio en jeu (page Spawns) :
spawn T/CT suivant, spawn précédent, lineup suivant du spawn courant. Logique pure — la
téléportation et l'affichage sont faits par main.py (menu_spawn)."""

from core.models import Lineup, Side, SpawnPoint


def lineups_at_spawn(spawn_id: str, lineups: list[Lineup]) -> list[Lineup]:
    """Lineups qui partent de ce spawn (instant lineups), dans un ordre stable."""
    return sorted((l for l in lineups if l.spawnPoint == spawn_id), key=lambda l: (l.spotName, l.id))


class SpawnCycler:
    """Spawn courant (camp + spawn) et lineup choisi parmi ceux qui en partent."""

    def __init__(self) -> None:
        self.side: Side | None = None
        self.spawn_id: str | None = None
        self._lineup_index = 0

    def reset(self) -> None:
        """Carte changée : plus de spawn courant."""
        self.side = None
        self.spawn_id = None
        self._lineup_index = 0

    def next_spawn(self, side: Side, spawns: list[SpawnPoint]) -> SpawnPoint | None:
        """Spawn suivant de `side` (premier du camp si on vient d'un autre camp), en boucle."""
        ordered = sorted(spawns, key=lambda s: s.index)
        if not ordered:
            return None
        position = self._position_in(ordered) if self.side == side else None
        spawn = ordered[0] if position is None else ordered[(position + 1) % len(ordered)]
        return self._go(side, spawn)

    def previous_spawn(self, spawns: list[SpawnPoint]) -> SpawnPoint | None:
        """Spawn précédent dans le camp courant, en boucle ; None sans spawn courant."""
        ordered = sorted(spawns, key=lambda s: s.index)
        position = self._position_in(ordered)
        if self.side is None or position is None:
            return None
        return self._go(self.side, ordered[(position - 1) % len(ordered)])

    def position(self, spawns: list[SpawnPoint]) -> tuple[int, int] | None:
        """(rang 1-based, nombre de spawns du camp) du spawn courant, pour « Spawn T 3 / 10 »."""
        ordered = sorted(spawns, key=lambda s: s.index)
        position = self._position_in(ordered)
        return None if position is None else (position + 1, len(ordered))

    def current_lineup(self, at_spawn: list[Lineup]) -> tuple[Lineup, int, int] | None:
        """(lineup choisi, rang 1-based, nombre) parmi les lineups du spawn courant."""
        if not at_spawn:
            return None
        index = self._lineup_index % len(at_spawn)
        return at_spawn[index], index + 1, len(at_spawn)

    def next_lineup(self, at_spawn: list[Lineup]) -> tuple[Lineup, int, int] | None:
        if not at_spawn:
            return None
        self._lineup_index = (self._lineup_index + 1) % len(at_spawn)
        return self.current_lineup(at_spawn)

    def _position_in(self, ordered: list[SpawnPoint]) -> int | None:
        return next((i for i, s in enumerate(ordered) if s.id == self.spawn_id), None)

    def _go(self, side: Side, spawn: SpawnPoint) -> SpawnPoint:
        self.side = side
        self.spawn_id = spawn.id
        self._lineup_index = 0
        return spawn
