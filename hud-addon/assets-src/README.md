# Sources graphiques du HUD

Issues de la maquette du HUD validée le 2026-12-05 (maquette supprimée depuis). Pas encore
intégrées au HUD : prévues pour l'étape « assets » (conversion en PNG puis compilation en
`.vtex_c` par les Workshop Tools ; le HUD les référencera en CSS `background-image:
url("s2r://…vtex")` plutôt qu'avec `<Image>`, voir les pièges de nvmxre/cs2-ui-kit).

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

## Carte du lineup en cours (étape 2, pas encore dans le HUD)

Bloc sous la ligne d'état, sur fond légèrement éclairci (`#ffffff0f`) :

- icône du type de grenade + nom du lineup (« Smoke CT depuis T spawn ») ;
- ligne secondaire : type · technique · nombre de waypoints (« Smoke · jumpthrow · 3 waypoints »).

États de la ligne d'état prévus, repris de la petite fenêtre de l'app :
aucun lineup en création, prêt à capturer, capture en cours, impact enregistré (vert),
téléporté au lineup N / M après navigation, erreur (rouge, ex. « Mauvaise carte : … »).
