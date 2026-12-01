# Platformer AI

Platformer AI je bakalársky projekt v Unity. Hráč si vyberie obtiažnosť, napíše tému sveta a prejde štyri kapitoly k záverečnej aréne. Po ceste preskakuje prekážky, zbiera predmety a skokom zhora zasahuje nepriateľov. Piata kapitola končí súbojom s bossom.

![Hráč na platforme v tretej kapitole sveta Clockwork orchard at dawn](docs/ukazky/clockwork-orchard-hra.png)

*Tretia kapitola sveta Clockwork orchard at dawn počas playtestu v Unity.*

## Ako sa tvorí svet

1. **Ollama** spracuje tému a číslo kapitoly do štruktúrovaného plánu. Plán obsahuje krátky príbeh, opisy pozadia a objektov, parametre nepriateľov a výber typu trasy.
2. **Unity** zostaví geometriu z procedurálnych pravidiel, typu trasy a seedu. Overí dostupnosť cesty a rozmiestni herné objekty.
3. **Stable Diffusion cez AUTOMATIC1111** podľa plánu vygeneruje pozadie, terén a grafiku práve použitých objektov. Sprity sa orežú a vyčistia, prípadne cez rembg. Pri nedostupnej službe vie hra použiť lokálny plán a náhradnú grafiku.
4. **Hra** počas hrania pripravuje ďalšiu kapitolu. Stav sveta, životy, skóre a skin hráča prenáša medzi kapitolami.

## Spustenie na Windows

1. Otvor priečinok repozitára v **Unity 6000.3.5f2**. Verzia je v [ProjectVersion.txt](ProjectSettings/ProjectVersion.txt).
2. Pre generovanú grafiku si priprav lokálnu **Ollama** s modelom `qwen3.5:2b-q4_K_M` a **AUTOMATIC1111** s povoleným API a checkpointom `dreamshaper_8`. Rembg je voliteľný. Tieto služby a modelové váhy sa inštalujú samostatne.
3. Spusť [Spustit-hru.cmd](Spustit-hru.cmd) a v Unity stlač **Play** v scéne `Assets/Scenes/MainMenu.unity`. Scénu môžeš otvoriť aj priamo v editore. Rozšírené nastavenie spúšťača je v [návode](Spustenie-hry.txt).

**Ovládanie** · `A` / `D` alebo šípky pre pohyb · `Space` pre skok · `Enter` pre začiatok kapitoly · `Esc` pre pauzu alebo návrat počas načítania.

## Vizuálne výsledky

[Galéria a výsledky testovania](docs/vysledky.md) obsahuje desať vygenerovaných tém, dve témy zopakované po opravách a snímky z hrania vrátane ukončenia súboja.

[![Dve ukážky po opravách s pozadím, terénom, hráčom a nepriateľmi](docs/ukazky/generovanie-po-opravach.jpg)](docs/vysledky.md#ukážky-po-opravách)

Pri vlastnom experimente exportuje komponent `AiGenerationTestRunner` do `GeneratedTestOutputs` obrázky, plány, prompty a metriky. Výsledky zaznamenávajú pôvod textúry, použitie náhrady a pripravenosť kapitoly na hranie.
