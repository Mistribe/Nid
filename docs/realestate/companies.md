# Modèle de données du module RealEstate : la SCI

> Statut : étape 1 de la #932. Décrit une SCI qui détient une maison, ses associés, ses situations et la valeur des parts.
> Références : `../core-data-model.md` §4 (détenteurs, accès), `README.md` (les biens du foyer), `loans.md` (ses crédits).

## 1. Vue d'ensemble

Une SCI est un `item` du Core (module `realestate`, genre `company`), en euros : nom, visibilité, niveau de partage et archivage viennent du registre. La maison, son crédit et les sommes dues aux associés sont des **chiffres datés de la SCI**, pas un bien ni un prêt du foyer : aucun écran ni calcul qui lit les biens ou les crédits ne les voit, donc rien n'est compté deux fois.

Un associé est une personne du foyer (adulte ou à charge) ou un proche hors du foyer, connu par son seul nom.

## 2. Tables (schéma `realestate`)

| Table | Champs | Contraintes |
|---|---|---|
| `company` | `item_id` (PK), `house_label`, `note`?, marques d'import | `xmin` est la version de toute la SCI : chaque écriture d'un associé ou d'une situation la fait avancer |
| `company_partner` | `id` (PK), `company_item_id`, `seq`, `person_id`?, `name`?, `shares` | `person_id` ou `name`, jamais les deux ; `shares` ≥ 1 |
| `company_statement` | `id` (PK), `company_item_id`, `as_of`, `house_value`, `loan_balance`, `note`? | une par SCI et par date ; maison > 0 ; crédit restant ≥ 0 |
| `company_partner_account` | (`statement_id`, `partner_id`) (PK), `company_item_id`, `amount` | ≥ 0 ; à un associé absent, rien n'est dû |

Toutes sont dans le journal d'audit, rattachées à l'`item`.

## 3. Règles

- **Associés** (`realestate.invalid_company_field`) : au moins une personne du foyer ; une même personne une seule fois ; des parts entières. Le total est leur somme, jamais saisi.
- **Retirer un associé** encore créancier dans la dernière situation est refusé (`realestate.partner_owed`). Sinon, les sommes que les situations plus anciennes lui devaient partent avec lui. Donner la ligne d'un associé à quelqu'un d'autre (une autre personne, ou un proche hors du foyer) compte comme un départ et une arrivée ; corriger le nom d'un proche n'en est pas un.
- **Situation** : datée au plus tard d'aujourd'hui, une par date (`realestate.statement_exists`) ; la dernière restante ne se supprime pas (`realestate.last_statement`).
- La répartition actuelle des parts vaut pour toute l'histoire (`../core-data-model.md` §4.2).
- Modifier la SCI, ses associés ou une situation porte la version lue ; dépassée, l'écriture est refusée (409, `realestate.company_conflict`). La suppression porte celle de l'`item`, que de nouvelles situations ne changent pas ; l'archivage n'en porte pas.

## 4. Valeur à une date

`CompanyMath` est le seul calcul, sur la dernière situation à cette date ou avant :

- valeur des parts = maison − crédit restant − sommes dues aux associés ;
- parts d'un associé = cette valeur × ses parts ÷ total des parts, au centime, au plus grand reste : les lignes font toujours le total ;
- total d'un associé = ses parts + ce que la SCI lui doit ;
- part du foyer = la somme des totaux de ses membres.

Exemple : Alice 400 parts, Bob 400, Paul (hors du foyer) 200 ; maison 300 000 €, crédit 100 000 €, 10 000 € dus à Alice. Les parts valent 190 000 € ; Alice 86 000 €, Bob 76 000 €, Paul 38 000 € ; part du foyer 162 000 €.

La valeur peut être négative (`company_negative`). Une situation est périmée après 400 jours (`valuation_stale`).

## 5. Détenteurs et accès

Les détenteurs de l'`item` sont les associés du foyer. Leurs points de base sont déduits de leurs parts, entre eux seulement (au moins 1 chacun, 10 000 en tout) : ils servent aux droits et aux pastilles, **jamais à un montant**.

- Lecture, écriture, partage et visibilité suivent `../core-data-model.md` §4.3. Une SCI privée a donc un seul associé du foyer ; elle peut en avoir hors du foyer.
- Changer les associés, même les seules parts d'un associé hors du foyer, demande d'être détenteur ; le niveau de partage `edit` suffit pour une situation.
- Le nom d'un associé hors du foyer ne sort jamais par les outils MCP (`list_companies`, `get_company`) : ils disent « Outside partner 1 ». Le nom de la SCI et les notes, saisis librement, sortent tels quels.

## 6. Dans le reste de Nid

- **Patrimoine** : une ligne par SCI, pour la part du foyer ; la répartition par personne prend le total de chaque associé, pas ses points de base. L'argent prêté par un associé du foyer est un versement, pas un gain ; l'entrée et l'archivage d'une SCI non plus.
- **Répartition** : immobilier, bloqué ; une dette quand la part est négative.
- **Projection** : la maison croît au taux de l'immobilier, le crédit et les sommes dues restent constants. Une SCI ne finance jamais un achat.
- **Engagements, biens, crédits, impôts** : rien, la SCI n'est ni un bien ni un crédit du foyer.
- **Import et export** : la section `companies` (`../import-format.md` §5.11).

## 7. Limites

Une maison déjà suivie dans Biens, et son crédit, s'archivent à la date de la première situation de la SCI (`README.md` §3.1) : leur passé reste, et rien n'est compté deux fois.

Une seule maison par SCI, des chiffres mis à jour à la main, l'euro seulement. Ni fiscalité, ni comptabilité, ni loyers, ni usufruit, ni estimation de succession (étapes 2 et 3 de la #932).
