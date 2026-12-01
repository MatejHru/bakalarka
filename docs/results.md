# Gallery and test results

[Back to the project overview](../README.md)

## Results after the fixes

These images come from rerunning two themes through Ollama and Stable Diffusion. The checkerboard indicates transparency around the sprites.

![Generated assets for an Arctic radio outpost and a volcanic glass observatory](showcase/generation-after-fixes.jpg)

| Theme | Stable Diffusion responses | Accepted Stable Diffusion assets | Procedural fallback |
| --- | ---: | ---: | --- |
| Arctic radio outpost under aurora | 8 | 8 | None |
| Volcanic glass observatory | 9 | 7 | Terrain |

The Arctic background shows an aurora, and the collectible has a clear silhouette. The volcanic theme produced a distinctive rocky horizon. Both volcanic terrain samples failed validation, so the final level used a procedural terrain texture.

## Ten themes from the original audit

Each row shows eight first-chapter asset slots. The **Fallback** label marks artwork generated procedurally. The batch used Ollama's `qwen3.5:2b-q4_K_M`, the `dreamshaper_8` checkpoint, and run seed `2026`. Stable Diffusion returned an image for all 87 requests. Four final assets used procedural fallbacks.

![Themes one through five, from the clockwork orchard to the origami monastery](showcase/generation-themes-01-05.jpg)

![Themes six through ten, from the Arctic outpost to the cloudship scrapyard](showcase/generation-themes-06-10.jpg)

## Gameplay

| Jumping and collecting items in chapter one | Victory screen |
| --- | --- |
| ![The player on the upper route after collecting an item](showcase/clockwork-orchard-upper-route.png) | ![The victory screen after chapter five](showcase/clockwork-orchard-victory.png) |

The first-chapter playtest covered movement, collecting items, stomping an enemy, and taking the exit. The victory screenshot comes from an assisted test of the final encounter. The fixed version also passed 144 route checks and Play Mode checks for falling, chapter transitions, and background coverage at three aspect ratios.

## Run the batch test locally

In the `Game` scene, enable **Auto Run On Start** on the `AiGenerationTestRunner` component and enter Play Mode. The default configuration uses Ollama. The runner writes images, prompts, and metrics to `GeneratedTestOutputs`. Open `summary.csv` for the batch summary and `metadata.json` for each case's plan and metrics. The `terrain_repeat_3x3.png` image shows the terrain tile repeated in a grid.
