# Sources graphiques du HUD

Issues de la maquette du HUD validée le 2026-12-05 (maquette supprimée depuis).

Les icônes de grenades du HUD sont **celles du jeu** (`panorama/images/icons/equipment/
smokegrenade|flashbang|hegrenade|molotov|decoy.vsvg`, référencées en CSS sans être copiées
dans l'addon) : rendu officiel, et pas de visuels tiers à redistribuer (les icônes des
HUD de tournoi ESL/PGL/BLAST appartiennent à ces organisateurs). Les SVG ci-dessous ne
sont plus utilisés que comme référence ; le logo n'est pas encore utilisé.

**Limites du rendu SVG de Panorama** (constatées en jeu avec nos propres SVG) : les
attributs de style de la racine `<svg>` sont ignorés (formes remplies en noir, sans
contour) → les mettre sur chaque forme ; les arcs de chemin (`a`/`A`) ne sont pas
dessinés → les convertir en courbes de Bézier (`C`). Cercles, droites et Béziers passent.

## Fichiers

- `logo.svg` : grenade au trait, en-tête du HUD (magenta).
- `smoke.svg`, `flash.svg`, `he.svg`, `molotov.svg`, `decoy.svg` : icônes de grenades,
  trait d'une couleur, 24 px de base.

## Palette (aucun jaune, orange ni sable : illisible sur les cartes sableuses)

| Rôle | Couleur |
|---|---|
| Accent (marque, numéros de touches, titre de page) | `#ff3cc8` |
| Valeur (carte, compteurs) | `#9fd8ff` |
| Succès | `#5ee89a` |
| Erreur | `#ff6b6b` |
| Texte secondaire | `#b8c2cc` |
| Icônes | `#d6dbe1` |
| Fond du panneau | `#0b0f14` (opaque) |

Police de la maquette : Barlow / Barlow Condensed (titres). Chargement d'une police
personnalisée par un HUD de carte non vérifié : à défaut, police du jeu.

## Carte du lineup en cours (dans le HUD)

Bloc sous la ligne d'état, sur fond légèrement éclairci (`#ffffff0f`) :

- icône du type de grenade (plus grande que le texte, blanc pur) + nom du lineup ;
- ligne secondaire : type de lancer (« Accroupi · Jumpthrow · clic droit », voir app/core/hud.py).

États de la ligne d'état prévus, repris de la petite fenêtre de l'app :
aucun lineup en création, prêt à capturer, capture en cours, impact enregistré (vert),
téléporté au lineup N / M après navigation, erreur (rouge, ex. « Mauvaise carte : … »).
