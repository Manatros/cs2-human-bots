**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · [Español](README.es.md) · **Français** · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Des bots CS2 au jeu humain, calibrés par rang

Des bots pour Counter-Strike 2 réglés à partir de vraies démos Premier et Compétitif : 13 niveaux de rang, 19 personnalités, équipes de rangs mixtes et une installation hors ligne séparée de votre dossier Steam.

*Version courte. La référence complète est le [README en anglais](../../README.md).*

> **Hors ligne uniquement.** Projet communautaire non officiel, non approuvé par Valve, à utiliser à vos risques. N’installez **jamais** le mod dans votre vrai dossier Steam et ne l’utilisez **jamais** sur des serveurs protégés par VAC ou des plateformes comme FACEIT. L’installateur crée une copie séparée et le launcher démarre toujours avec `-insecure +sv_lan 1`. Lisez d’abord [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Ce que font les bots

- **Calibrés sur de vraies démos :** taux de headshots, grenades par manche, dégâts d’utilitaires, distance des duels et trades sont comparés à des matchs humains.
- **19 personnalités :** joueurs agressifs, neutres et défensifs dans cinq rôles, plus des profils typiques de SoloQ. Modifiables dans `personalities.json`.
- **Équipes mixtes :** des joueurs de 5k à 25k dans la même équipe, comme dans un vrai groupe d’amis.
- **Décisions humaines :** feintes, clutchs, manches eco, dons d’armes et erreurs adaptées au rang.
- **Ordres par chat ou ping :** dites à vos coéquipiers où aller, sans ouvrir la console.
- **Cartes personnalisées :** testez avec des bots des cartes du Workshop ou vos propres créations.

## Démarrage rapide (Windows)

1. Téléchargez et décompressez le [ZIP de la version](https://github.com/Manatros/cs2-human-bots/releases) et [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Lancez `launcher\Launch-HumanBots.bat` (à partir de la v1.3.0) et configurez la sandbox. Elle occupe environ 500 Mo et doit se trouver sur le même lecteur NTFS que CS2.
3. Choisissez une carte et un préréglage, puis lancez la partie hors ligne.

Sans le launcher, utilisez PowerShell depuis le dossier décompressé :

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Rangs et préréglages

| Groupe | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Compétitif** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Pro** | `pro` |
| **Préréglages** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Commandes dans le chat du jeu (à partir de la v1.3.0)

| Commande | Effet |
|---|---|
| `!a` `!b` `!mid` | Attaquer A, B ou le milieu |
| `!fake a` `!fake b` `!split a` `!split b` | Feinter un site ou se séparer par le milieu |
| `!eco` `!force` `!save` | Économiser, forcer l’achat ou garder les armes |
| `!drop` | Demander une arme à un coéquipier |
| `!auto` | Laisser les bots décider à nouveau |
| `!rank p15k` | Changer de rang (hôte/admin uniquement) |
| `!preset friendgroup` | Charger un préréglage (hôte/admin uniquement) |
| `!bots` | Afficher toutes les commandes |

## En cas de problème

- **L’installation échoue :** vérifiez que la sandbox et CS2 sont sur le même lecteur NTFS.
- **Les bots ne réagissent pas :** vérifiez que CS2-Bot-Improver est installé dans la sandbox. HumanBots ne fonctionne pas sans `BotControllerApi`.
- **Avant de jouer en ligne :** fermez complètement le jeu hors ligne et lancez CS2 normalement depuis Steam.

## En savoir plus (English)

- [Launcher et commandes de chat](../LAUNCHER.md)
- [Personnalités](../PERSONALITIES.md)
- [Mesures](../RANK_BENCHMARKS.md)
- [Cartes personnalisées](../CUSTOM_MAPS.md)
- [Serveur dédié](../../README.md#dedicated-server-admin)

Une erreur de traduction ? Ouvrez une issue ou une pull request.
