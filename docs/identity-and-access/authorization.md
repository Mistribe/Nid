# Autorisation

> Statut : brouillon. Comment l'accès à chaque élément est décidé : acteur, portées, pipeline, règles de lecture et d'écriture, garde de sortie.
> Références : `README.md`, `../core-data-model.md` §4 (matrice de droits, propriété), `../architecture.md` §5.4 (Synapse, pipelines), `access-tests.md` (vérification).

---

## 1. Acteur

Chaque requête Synapse s'exécute pour un `Actor`, posé dans le contexte par un comportement de pipeline. Les handlers ne lisent jamais `HttpContext`.

| Champ | Valeurs |
|---|---|
| `kind` | `person` (adulte), `system` (tâche planifiée, éventuellement au nom d'une personne). L'ancien `worker` disparaît (#171) : un worker n'appelle plus `nid`, `nid` l'appelle (`../ai/README.md` §3) |
| `person_id` | L'adulte concerné ; vide pour une tâche sans données de foyer (taux de change, catalogue) |
| `via` | `ui`, `api`, `mcp`, `job`, `import`, `assistant` (l'assistant dans l'application, `ActorOrigin.Assistant` : portées `read` et `write`, refusé sur `IBrowserOnly` et `IConfirmedInBrowser`, `../ai/README.md` §8.1) |
| `scopes` | `read`, `write`, `write:direct` |
| `is_admin` | Vrai pour une session navigateur dont la `person` est admin, et pour `system` ; **toujours faux pour un jeton**, même celui d'un admin |

Une session navigateur porte toutes les portées ; un jeton (`tokens-and-credentials.md`) en porte un sous-ensemble. Un `dependent` n'est jamais un acteur.

`is_admin` est relu en base à chaque requête par le point d'entrée HTTP (`ActorFilter`), avec la personne elle-même — pas par le validateur de cookie : rien du rôle n'est dans le cookie. Il **n'ouvre aucun élément** : `Readers` et `Writers` (§5) l'ignorent.

## 2. Pipeline

Ordre d'exécution des comportements (par `IOrderedPipelineBehavior.Order`, valeur basse = extérieur) :

| Étape | Rôle |
|---|---|
| 1. Trace et journal | Identifiant de requête, OpenTelemetry |
| 2. Acteur | Session, jeton ou tâche → `Actor` ; sans acteur, `401` |
| 2 bis. Admin | Une requête `IAdminOnly` d'un acteur non admin est refusée : `403 platform.admin_required` |
| 3. Portée | Voir §3 ; un jeton est d'abord refusé sur une requête `IBrowserOnly` (`403 platform.browser_only`). Avec l'assistant dans l'application, la règle de `IBrowserOnly` et `IConfirmedInBrowser` devient : refuser quand `TokenId is not null` **ou** `Via == Assistant`, en gardant l'exemption de la simulation des `propose_delete_*` pour `IConfirmedInBrowser` (`../ai/README.md` §8.1) |
| 4. Accès | Contrôle sur l'élément visé (§4 et §5) |
| 5. Validation, transaction, handler | Pas d'étape d'idempotence : aucun client n'envoie `Idempotency-Key` (`../architecture.md` §7, #507) |
| 6. Garde de sortie | Voir §7 |

Les étapes 2, 2 bis, 3 et 4 sont les contrôles de `UnambitiousFx.Synapse.Authorization` (`NidAuthorization.AddNidAuthorization`) : `ActorPrincipal` leur présente l'`Actor` (la hiérarchie des portées de `Actor.Has`, le rôle `admin` pour `is_admin`), `ItemAccessPolicy` répond pour l'élément visé (illisible ou absent : masqué, `404` ; lisible sans le droit demandé : refusé, `403`), `ItemAccessDenials` consigne le refus, `DenialFailure` garde les codes et les phrases de Nid. Les comportements propres à Nid (audit, `BrowserOnlyBehavior`, `ItemCreationBehavior` pour les propriétaires d'une création, l'accès aux ressources des modules qui ne sont pas des éléments — banque activée, compte et ligne bancaires, document, proposition, visibilité d'un scénario, avis d'imposition, #516 —, masquage des documents, garde de sortie) se placent dans les intervalles de `AuthorizationBehaviorOrder` (`PipelineOrder`).

**Vérifié** (`../spikes.md` §3) : l'ordre suit `Order`, quel que soit l'ordre d'enregistrement, et un comportement peut court-circuiter. Les comportements communs sont déclarés par le host (`[assembly: SynapseGlobalBehavior]` et son propre `RegisterGroup` enregistré) : `[PipelineBehavior]` ne se propage que vers les assemblies référencées, pas vers les modules qui référencent `Platform`.

## 3. Portées

| Requête | Exige |
|---|---|
| Requête de lecture | `read` |
| Commande directe (par défaut, toute commande) | `write:direct` |
| Soumission d’une proposition (`SubmitProposalCommand`) | `write` |

- `write:direct` inclut `write`, qui inclut `read`.
- **Règle explicite** (D10, `../architecture.md` §3) : toute commande exige `write:direct`, sauf `SubmitProposalCommand` qui exige `write`. Une commande directe sans `write:direct` est refusée : `403 insufficient_scope`. Il n’y a pas de conversion automatique en `Proposal` : l’assistant soumet une proposition, une personne la valide depuis le navigateur.

## 4. Marqueurs de requête

Définis dans `Core.Contracts`.

| Marqueur | Contrôle |
|---|---|
| `IItemScoped { ItemId, Access }` | `Access` : `Read`, `Write`, `Own` (le niveau de partage, la visibilité, les propriétaires : §5). Vérifié à l'étape 4 |
| `ICreatesItem { Owners, Visibility }` | Vérifié à la création (§5) |
| `IHouseholdQuery` | Requête de liste : le handler filtre avec `IVisibleItems` (§6) |
| `[NoItemAccess]` | Données de référence : catalogue, taux, réglages |
| `IAdminOnly` | Réservé aux admins (étape 2 bis) : zone admin, saisie manuelle et synchronisation des taux, journal des collectes, journal et synchronisation du catalogue. Ne touche aucun élément — sauf le catalogue : la synchronisation enregistre, côté hôte seulement, les identifiants des abonnements qui utilisaient les clés adoptées ou en conflit, et son journal est filtré par `IVisibleItems` pour son lecteur (`../superpowers/specs/2026-09-24-provider-catalog-design.md` §3.6) |

Un **test d'architecture** exige que toute requête porte un marqueur ou l'exemption explicite : un oubli fait échouer la CI.

## 5. Règles d'accès

Source unique : deux fonctions pures, testées par propriétés (`access-tests.md`).

| Fonction | Définition |
|---|---|
| `Readers(item)` | `private` → le propriétaire seul ; sinon les deux adultes |
| `Writers(item)` | Un propriétaire `dependent` → les deux adultes ; sinon `shared` au niveau `edit` → les deux adultes ; sinon `private` → le propriétaire ; sinon un seul propriétaire → lui ; sinon → tous les propriétaires |

Un élément `shared` a un **niveau de partage** (#294), choisi par ses propriétaires à la création et ensuite (« Partage ») :

- **`view`, lecture seule** (le défaut, et le niveau de tout élément partagé d'avant #294) : les deux adultes lisent, les propriétaires écrivent.
- **`edit`, lecture et modification** : les deux adultes lisent et écrivent, sans que l'autre devienne propriétaire ; ses parts et les chiffres attribués à chacun ne changent pas.

Un élément `private` n'a pas de niveau (il est stocké `view`). Le niveau ne change que `Writers` : tout ce qui s'appuie dessus (écrire, décider une proposition, en être notifié, rattacher un document) suit. **Modifier n'est pas posséder** : le niveau, la visibilité et les propriétaires restent aux propriétaires (`Own` : la règle de création ci-dessous, sur l'état actuel).

| Opération | Règle |
|---|---|
| Lire | `Readers` |
| Écrire (valorisation, flux, modification, archivage) | `Writers` |
| **Créer** un élément | L'acteur est l'un des propriétaires, ou tous les propriétaires sont des `dependent`. On ne crée pas un élément au seul nom de l'autre adulte |
| **Changer les propriétaires** | L'acteur est propriétaire de l'état **actuel** (`Own`) — être dans `Writers` ne suffit pas : un adulte qui modifie un élément au niveau `edit` ne s'en rend pas propriétaire ; le résultat respecte les invariants du Core. Un adulte ne peut jamais s'ajouter lui-même à l'élément de l'autre. Se retirer d'un élément est un transfert explicite (confirmation dans l'interface) |
| Changer la visibilité | Le propriétaire seul (`Own`, `../core-data-model.md` §4.3). `private` → `shared` révèle l'élément à l'autre immédiatement |
| Changer le niveau de partage | Les propriétaires (`Own`), jamais un adulte qui ne fait que modifier l'élément. Repasser en `view` lui retire l'écriture tout de suite ; une proposition qu'il a soumise reste en attente pour les propriétaires. Aucun outil MCP ne le propose : c'est un geste du propriétaire dans l'application |
| Proposition | Création : mêmes droits que l'écriture directe sur la cible. Lecture : `Readers` de la cible, sauf une proposition soumise par l'assistant dans l'application (`via: assistant`), visible de son seul auteur tant qu'elle est en attente ; le dédoublonnage et le remplacement ne jouent alors qu'entre les propositions en attente de cet auteur (`../ai/README.md` §8.2). **Décision : `Writers`** de la cible. Sans cible : la personne concernée seule |
| Document | Rattacher à un élément : `Writers`. Lire : le déposant et les `Readers` des éléments liés |

## 6. Erreurs et listes

**Existence non divulguée**

| Situation | Réponse |
|---|---|
| Élément qu'on ne peut pas lire | `404 not_found`, comme s'il n'existait pas |
| Élément lisible mais non modifiable | `403 forbidden` |
| Portée de jeton insuffisante | `403 insufficient_scope` |
| Requête réservée aux admins, acteur non admin | `403 platform.admin_required` (pas de `404` : la zone admin est la même pour tous les foyers, rien à cacher) |

**Listes filtrées**
- `IVisibleItems.For(personne, portée)` renvoie les identifiants lisibles : `Household` (éléments partagés seulement) ou `Me` (partagés et mes privés). Les modules filtrent avec `WHERE item_id = ANY(@ids)` ; le volume est de quelques centaines d'éléments.
- Chaque DTO d'élément porte `access: { can_write }`, calculé **en lot** par Core (pas d'appel par ligne). L'interface l'utilise pour l'état lecture seule.

## 7. Garde de sortie

- Les réponses de requêtes implémentent `IExposesItems` (liste des `ItemId` renvoyés). Un comportement vérifie qu'ils appartiennent tous à l'ensemble visible.
- Si l'un n'y est pas : **aucune donnée n'est renvoyée**, la requête échoue en `500`, un événement `access_violation` est journalisé et un email « critique » part aux deux adultes.
- Un élément **supprimé pendant la lecture** n'est pas une fuite : si aucun des éléments en trop n'existe encore, la réponse n'est pas envoyée et la requête (jamais une commande) est relue, trois lectures au plus, chacune contrôlée de la même façon. Un seul élément qui existe encore suffit à refuser.
- C'est une **seconde barrière**, pas la première : le contrôle de l'étape 4 et le filtrage des listes restent la règle.

## 8. Autres vecteurs de fuite

| Vecteur | Traitement |
|---|---|
| Totaux du foyer | Excluent les éléments privés ; jamais calculés par « total moins partagé » |
| Résumé mensuel | Construit **au nom de chaque adulte** (acteur `system` avec `person_id`) et envoyé séparément |
| Journal d'audit | Filtré par les mêmes règles (`administration-and-audit.md` §4) |
| Export | Applique déjà la visibilité (`../import-format.md` §10) |
| Journaux techniques | Ni libellés ni montants au niveau info |
| Tableau de bord, MCP | Mêmes requêtes que l'API, donc mêmes contrôles |
| Zone admin | Aucun libellé, aucun montant, **aucun compteur d'éléments** (un total révélerait l'existence d'éléments privés de l'autre adulte) |
| Logs d'une tâche (zone admin, #266) | Le fichier d'une exécution ne garde que les lignes du job (`Nid.Host.Jobs.*`, des codes), et des autres catégories les avertissements et erreurs, écrits comme leur modèle sans les valeurs (« failed for person {Person} ») : ni SQL, ni identifiant, ni libellé ; une exception, son type et son message |

## 9. Jobs, workers et import

- Les tâches de maintenance (taux, catalogue) n'ont pas de `person_id` et aucun accès aux éléments. Exception bornée : la synchronisation du catalogue enregistre, côté hôte seulement, les identifiants des abonnements qui utilisaient une clé adoptée ou en conflit, et le journal n'en montre à chaque lecteur que ce que `IVisibleItems` lui laisse voir (`../superpowers/specs/2026-09-24-provider-catalog-design.md` §3.6).
- **Extraction** : `nid` relève le résultat chez le worker apparié (`../ai/README.md` §3) ; le module `Ai` crée la `Proposal` pour la personne qui a créé le job et **revérifie le droit d'écriture** sur la cible au moment de la création.
- **Import** : exécuté via l'interface ou l'API avec `write:direct` (`../import-format.md`).
