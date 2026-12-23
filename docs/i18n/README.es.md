**Language:** [English](../../README.md) · [简体中文](../../README.zh-CN.md) · [Русский](../../README.ru.md) · [Português (BR)](../../README.pt-BR.md) · [Deutsch](README.de.md) · **Español** · [Français](README.fr.md) · [Italiano](README.it.md) · [Polski](README.pl.md) · [Čeština](README.cs.md) · [Українська](README.uk.md) · [Türkçe](README.tr.md) · [العربية](README.ar.md) · [日本語](README.ja.md) · [한국어](README.ko.md) · [Bahasa Indonesia](README.id.md) · [Tiếng Việt](README.vi.md)

# CS2 HumanBots: Bots de CS2 que juegan como personas, calibrados por rango

Bots para Counter-Strike 2 ajustados con demos reales de Premier y Competitivo: 13 niveles de rango, 19 personalidades, equipos de rangos mixtos y una instalación sin conexión separada de tu carpeta de Steam.

*Versión resumida. La referencia completa es el [README en inglés](../../README.md).*

> **Solo para jugar sin conexión.** Proyecto no oficial de la comunidad, no aprobado por Valve; úsalo bajo tu propia responsabilidad. **Nunca** instales el mod en tu carpeta real de Steam ni lo uses en servidores protegidos por VAC o plataformas como FACEIT. El instalador crea una copia separada y el launcher siempre inicia con `-insecure +sv_lan 1`. Lee antes [SECURITY_VAC.md](../../SECURITY_VAC.md).

## Qué ofrecen los bots

- **Calibrados con demos reales:** el porcentaje de headshots, las granadas por ronda, el daño de utilidad, la distancia de los duelos y los trades se comparan con partidas humanas.
- **19 personalidades:** jugadores agresivos, neutrales y defensivos en cinco roles, además de perfiles típicos de SoloQ. Se editan en `personalities.json`.
- **Equipos mixtos:** jugadores de 5k a 25k en el mismo equipo, como en un grupo de amigos real.
- **Decisiones humanas:** fakes, clutches, rondas eco, armas compartidas y errores acordes al rango.
- **Órdenes por chat o ping:** indica a tus compañeros adónde ir sin abrir la consola.
- **Compatibles con mapas propios:** prueba con bots mapas de Workshop o creados por ti.

## Inicio rápido (Windows)

1. Descarga y descomprime el [ZIP de la versión](https://github.com/Manatros/cs2-human-bots/releases) y [CS2-Bot-Improver](https://github.com/ed0ard/CS2-Bot-Improver).
2. Ejecuta `launcher\Launch-HumanBots.bat` (desde la v1.3.0) y configura el sandbox. Ocupa unos 500 MB y debe estar en la misma unidad NTFS que CS2.
3. Elige mapa y preset, e inicia la partida sin conexión.

Sin el launcher, usa PowerShell desde la carpeta descomprimida:

```powershell
powershell -ExecutionPolicy Bypass -File installer/install_sandbox.ps1 -BotImproverDir "path\to\CS2-Bot-Improver"
powershell -ExecutionPolicy Bypass -File installer/launch_offline.ps1 -Map de_dust2 -Rank p15k
```

## Rangos y presets

| Grupo | ID |
|---|---|
| **Premier** | `p5k`, `p10k`, `p15k`, `p20k`, `p25k` |
| **Competitivo** | `c_s2`, `c_se`, `c_gn2`, `c_mg1`, `c_dmg`, `c_lem`, `c_ge` |
| **Profesional** | `pro` |
| **Presets** | `friendgroup`, `silver`, `balanced`, `faceit10`, `pro`, `soloq` |

## Comandos en el chat del juego (desde la v1.3.0)

| Comando | Efecto |
|---|---|
| `!a` `!b` `!mid` | Atacar A, B o medio |
| `!fake a` `!fake b` `!split a` `!split b` | Fingir un ataque o dividirse por medio |
| `!eco` `!force` `!save` | Ahorrar, forzar compra o guardar armas |
| `!drop` | Pedir un arma a un compañero |
| `!auto` | Los bots vuelven a decidir por sí mismos |
| `!rank p15k` | Cambiar el rango (solo anfitrión/admin) |
| `!preset friendgroup` | Cargar un preset (solo anfitrión/admin) |
| `!bots` | Mostrar todos los comandos |

## Solución de problemas

- **Falla la instalación:** comprueba que el sandbox y CS2 estén en la misma unidad NTFS.
- **Los bots no responden:** comprueba que CS2-Bot-Improver esté instalado en el sandbox. HumanBots no funciona sin `BotControllerApi`.
- **Antes de jugar en línea:** cierra por completo el juego sin conexión e inicia CS2 normalmente desde Steam.

## Más información (English)

- [Launcher y comandos de chat](../LAUNCHER.md)
- [Personalidades](../PERSONALITIES.md)
- [Mediciones](../RANK_BENCHMARKS.md)
- [Mapas propios](../CUSTOM_MAPS.md)
- [Servidor dedicado](../../README.md#dedicated-server-admin)

¿Has visto un error de traducción? Abre un issue o un pull request.
