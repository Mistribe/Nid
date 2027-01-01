# Modèle de données du module RealEstate : la SCI

> Statut : étape 1 de la #932, et la succession d'un associé (étapes 2 et 3). Décrit une SCI qui détient une maison, ses associés, ses situations, la valeur des parts et ce qu'elles deviennent au décès d'un associé.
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
| `partner_family` | `partner_id` (PK), `company_item_id`, `family_union`, `regime`?, `shares_of_couple`, `partner_shares_of_couple`, `gift_between_spouses`, `other_assets`? | une par associé ; `regime` pour un mariage seulement |
| `partner_relative` | `id` (PK), `partner_id`, `company_item_id`, `seq`, `link`, `person_id`? ou `linked_partner_id`? ou `name`?, `birth_date`?, `of_couple`, `will_percent`? | 50 au plus ; un seul porte `will_percent` |
| `partner_gift` | `id` (PK), `relative_id`, `company_item_id`, `seq`, `given_on`, `amount`, `exempt` | `amount` > 0 ; 50 au plus par proche |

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
- Changer les associés, même les seules parts d'un associé hors du foyer, ou une situation familiale demande d'être détenteur ; le niveau de partage `edit` suffit pour une situation.
- Le nom d'un associé hors du foyer ne sort jamais par les outils MCP (`list_companies`, `get_company`) : ils disent « Outside partner 1 ». Le nom de la SCI et les notes, saisis librement, sortent tels quels. Aucune situation familiale, aucun don, aucun testament ne sort par ces outils.

## 6. Dans le reste de Nid

- **Patrimoine** : une ligne par SCI, pour la part du foyer ; la répartition par personne prend le total de chaque associé, pas ses points de base. L'argent prêté par un associé du foyer est un versement, pas un gain ; l'entrée et l'archivage d'une SCI non plus.
- **Répartition** : immobilier, bloqué ; une dette quand la part est négative.
- **Projection** : la maison croît au taux de l'immobilier, le crédit et les sommes dues restent constants. Une SCI ne finance jamais un achat.
- **Engagements, biens, crédits, impôts** : rien, la SCI n'est ni un bien ni un crédit du foyer.
- **Import et export** : la section `companies` (`../import-format.md` §5.11).

## 7. Limites

Une maison déjà suivie dans Biens, et son crédit, s'archivent à la date de la première situation de la SCI (`README.md` §3.1) : leur passé reste, et rien n'est compté deux fois.

Une seule maison par SCI, des chiffres mis à jour à la main, l'euro seulement. Ni fiscalité, ni comptabilité, ni loyers, ni parts déjà partagées entre usufruit et nue-propriété.

## 8. Succession

« Si cet associé décédait aujourd'hui » : un ordre de grandeur, pas le travail d'un notaire. Tout est calculé par le serveur (`EstateMath`), avec les barèmes datés de `EstateRules`.

**Situation familiale** (`FamilyRules`, `realestate.invalid_family_field`) : une par associé, du foyer ou non. Enregistrer remplace tout. Un proche est une personne du foyer, un autre associé hors du foyer ou un nom saisi, une seule fois. Un associé hors du foyer a un montant saisi pour ses autres biens, 0 compris. La situation part avec l'associé ou la SCI ; quand un associé hors du foyer quitte la SCI, son nom reste là où il est cité comme proche.

**Actif** :

- les parts (§4) et ce que la SCI doit à l'associé ; négatifs, ils comptent pour 0. Mariage sans contrat : des parts qui appartiennent au couple, quel que soit l'époux qui les porte, la moitié ;
- les autres biens : le montant saisi, sinon la part de la personne dans chaque élément que le lecteur voit (`IPersonHoldings`), dettes déduites, sans cette SCI ni les assurances-vie, dont le total est donné à part. Deux lecteurs peuvent donc avoir deux chiffres ;
- plus 5 % de meubles, moins 1 500 € de frais d'obsèques.

**Héritiers** :

| Situation | Héritiers |
|---|---|
| Mariage, tous les enfants sont du couple | Au choix : l'usufruit de tout, les enfants en nue-propriété ; ou 1/4, les enfants 3/4 |
| Mariage, un enfant d'une autre union | Conjoint 1/4, enfants 3/4 |
| Mariage sans enfant | Deux parents : 1/4 chacun, conjoint 1/2. Un : 1/4, conjoint 3/4. Aucun : le conjoint, tout |
| Pas de mariage, des enfants | Les enfants, à parts égales |
| Pas de mariage ni d'enfant | 1/4 par parent vivant, le reste aux frères et sœurs ; sans eux, les parents, tout |

Un testament est servi d'abord, dans la limite de ce que la loi laisse libre : 1/2 avec un enfant, 1/3 avec deux, 1/4 au-delà, 3/4 avec un conjoint sans enfant, qui garde alors au moins 1/4, pris s'il le faut sur ce que la loi donne aux parents. Chacun reçoit la même fraction de chaque bien ; les parts de la SCI restent entières, au plus grand reste.

**Droits**, par héritier : ce qu'il reçoit moins son abattement, au barème de son lien. Le conjoint et le partenaire de PACS n'en paient pas. Les dons de moins de 15 ans consomment d'abord l'abattement et les premières tranches : droits = barème(dons + reçu − abattement) − barème(dons − abattement). L'usufruit dépend de l'âge du conjoint, au dernier anniversaire.

**Exemples**, sur la SCI du §4 :

1. Paul, sans conjoint, deux enfants, Alice et Marc, 150 000 € d'autres biens : 38 000 + 150 000 + 9 400 − 1 500 = 195 900 € ; 97 950 € chacun, sous l'abattement de 100 000 € : 0 €. La SCI : Alice 500, Bob 400, Marc 100.
2. Le même avec 350 000 € d'autres biens : 405 900 € ; 102 950 € imposables chacun ; 18 784 € de droits chacun.
3. Le même, Alice ayant reçu 60 000 € cinq ans plus tôt : 162 950 € imposables ; 30 784 € pour elle, 18 784 € pour Marc.
4. Bob, marié sans contrat à Alice, 45 ans, un enfant, Léa ; ses parts sont au couple ; 100 000 € d'autres biens : 143 400 €. Usufruit : Léa est imposée sur 40 %, 57 360 €, soit 0 € ; elle a 200 parts en nue-propriété, dont Alice a l'usage. Un quart : Léa reçoit 107 550 €, soit 378 € de droits.

**Pas de chiffre plutôt qu'un chiffre faux** (`reason`) : `estate.situation_missing`, `estate.contract_unsupported` (un autre contrat de mariage), `estate.no_heir`, `estate.partner_birth_date_missing`.

**À savoir** (`warnings`) : `negative_shares`, `will_capped`, `gifts_unequal`, `gift_2027` (un don d'argent de 2027, dont le rappel n'est pas confirmé), `family_return`, `partner_part_may_differ`, `couple_assets` (seulement pour un montant calculé par Nid), `pacs_no_will`, `per_in_estate`, `value_missing`, `valuation_stale`.

**Non compté** : l'abattement de 20 % sur la résidence principale, une décote sur les parts, un handicap, un frère ou une sœur qui vivait avec l'associé, les droits sur l'assurance-vie, les petits-enfants qui remplacent un enfant décédé, un petit-enfant ou un grand-parent cité dans un testament (le formulaire dit de ne pas les indiquer), les clauses d'agrément des statuts.
