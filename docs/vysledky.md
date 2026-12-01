# Galéria a výsledky testovania

[Späť na prehľad projektu](../README.md)

## Ukážky po opravách

Obrázky vznikli opakovaním dvoch tém cez Ollama a Stable Diffusion. Šachovnica pod spritmi znázorňuje priehľadné pozadie.

![Výstupy pre arktickú stanicu a observatórium so sopečným sklom](ukazky/generovanie-po-opravach.jpg)

| Téma | Odpovede zo Stable Diffusion | Schválené textúry zo Stable Diffusion | Procedurálna náhrada |
| --- | ---: | ---: | --- |
| Arctic radio outpost under aurora | 8 | 8 | Žiadna |
| Volcanic glass observatory | 9 | 7 | Terén |

Pri arktickej téme je v pozadí polárna žiara a zberateľný predmet má jasný obrys. Vulkanická téma vytvorila výrazný horizont so skalami. Kontrola materiálu zamietla obe vzorky terénu, takže výsledný terén je procedurálny.

## Desať tém z pôvodného auditu

Každý riadok ukazuje osem pozícií pre textúry prvej kapitoly od pozadia po zberateľný predmet. Štítok **náhrada** označuje textúru vytvorenú lokálne. Dávka použila Ollama `qwen3.5:2b-q4_K_M`, checkpoint `dreamshaper_8` a seed relácie `2026`. Stable Diffusion vrátilo 87 obrázkov z 87 požiadaviek. Štyri finálne textúry dostali procedurálnu náhradu.

![Prvých päť tém. Mechanický sad, hubové metro, zatopená knižnica, sopečné observatórium a origami kláštor](ukazky/generovanie-temy-01-05.jpg)

![Ďalších päť tém. Arktická stanica, koralová železnica, strešný včelín, soľná katedrála a vrakovisko vzducholodí](ukazky/generovanie-temy-06-10.jpg)

## Ukážky z hry

| Skákanie a zber v prvej kapitole | Záverečná obrazovka |
| --- | --- |
| ![Hráč na hornej trase po zbere bodového predmetu](ukazky/clockwork-orchard-skok-a-zber.png) | ![Víťazná obrazovka po skončení piatej kapitoly](ukazky/clockwork-orchard-vitazstvo.png) |

V prvej kapitole fungoval pohyb, zber predmetov, zásah nepriateľa zhora aj prechod cez východ. Víťazná obrazovka pochádza z asistovanej kontroly záverečného súboja. Opravená verzia navyše prešla 144 kontrolami trás a Play Mode testom fyzikálneho pádu, prechodu kapitol a pokrytia pozadia pri troch pomeroch strán.

## Vlastné meranie

V scéne `Game` zapni na komponente `AiGenerationTestRunner` voľbu **Auto Run On Start** a spusti Play Mode. Predvolené nastavenie používa Ollama. Po skončení dávky nájdeš v `GeneratedTestOutputs` súhrn `summary.csv`, plán a metriky v `metadata.json` a obrázky. `terrain_repeat_3x3.png` ukazuje opakovanie terénnej dlaždice vedľa seba.
