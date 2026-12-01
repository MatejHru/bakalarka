# Platformer AI

Platformer AI is a 2D Unity platformer built as a bachelor's thesis prototype. Choose a difficulty and enter a theme, such as **Clockwork orchard at dawn**. Jump across platforms, collect items, and stomp enemies on your way through four chapters and a final boss arena.

![The player standing on a platform in chapter three of Clockwork orchard at dawn](docs/showcase/clockwork-orchard-gameplay.png)

*Chapter three of Clockwork orchard at dawn during a Unity playtest.*

## How a theme becomes a level

1. **Ollama** turns the theme into a structured plan with visual prompts, enemy parameters, and a route type. The opening plan also includes a short story.
2. **Unity** builds the geometry using procedural rules, the route type, and a seed. It checks that the route is reachable and places gameplay objects.
3. **Stable Diffusion**, through AUTOMATIC1111, uses the prompts to generate backgrounds, terrain textures, and sprites. The game crops and cleans up the sprites and can use rembg to remove their backgrounds. Local plans and fallback artwork keep the game playable when the AI services are unavailable.
4. **The game** prepares the next chapter while you play and carries over your lives, score, and character appearance.

## Run on Windows

1. Install **Unity 6000.3.5f2** and add the repository folder in Unity Hub.
2. To use AI-generated artwork, set up **Ollama** with `qwen3.5:2b-q4_K_M` and **AUTOMATIC1111** with its API enabled and the `dreamshaper_8` checkpoint. rembg is optional.
3. Run [the Windows launcher](Spustit-hru.cmd), then press **Play** in `Assets/Scenes/MainMenu.unity`. To play with fallback artwork, you can open the same scene directly in Unity.

See the [Windows setup guide](docs/windows-setup.md) for service addresses, launcher options, and custom installation paths.

**Controls** · `A` / `D` or arrow keys to move · `Space` to jump · `Enter` to start a chapter · `Esc` to pause or go back while loading.

## Visual results

The [gallery and test results](docs/results.md) show ten original test themes, two themes rerun after fixes, and gameplay screenshots including the victory screen.

[![Two themes showing generated backgrounds, terrain, and character sprites](docs/showcase/generation-after-fixes.jpg)](docs/results.md#results-after-the-fixes)

## Academic material

The [thesis and defense overview](docs/thesis.md) introduces both documents in English and links to the original files and the thesis's English abstract.
