# Windows setup

[Back to the project overview](../README.md)

1. Install the Unity Editor version listed in [ProjectVersion.txt](../ProjectSettings/ProjectVersion.txt).
2. For AI generation, set up Ollama with `qwen3.5:2b-q4_K_M` or `mistral:7b` and AUTOMATIC1111 with its API enabled and the `dreamshaper_8` checkpoint. rembg is optional. Install the services and model weights separately.
3. Run [the Windows launcher](../Spustit-hru.cmd), then press **Play** in Unity's `MainMenu` scene. You can also open the scene yourself and play with local plans and fallback artwork when AI services are unavailable.

## Launcher options

From the repository root, use `./Spustit-hru.ps1 -CheckOnly` to check the setup without opening Unity. Use `./Spustit-hru.ps1 -ServicesOnly` to prepare the AI services without opening Unity. The launcher can start installed services or reuse APIs that are already running.

| Service | Default address |
| --- | --- |
| Ollama | `http://127.0.0.1:11434` |
| Stable Diffusion | `http://127.0.0.1:7860` |
| rembg | `http://127.0.0.1:7000` |

For custom paths, create `Spustit-hru.local.psd1` next to the launcher. For example:

```powershell
@{
    UnityEditor = 'D:\Unity\6000.3.5f2\Editor\Unity.exe'
    OllamaExecutable = 'D:\AI\Ollama\ollama.exe'
    OllamaModels = 'D:\AI\Ollama\models'
    OllamaModel = 'qwen3.5:2b-q4_K_M'
    WebUiRoot = 'D:\AI\stable-diffusion-webui'
    StableDiffusionCheckpoint = 'dreamshaper_8'
    RembgUrl = 'off'
}
```

Paths can be relative to the project root. Other settings include `OllamaUrl`, `StableDiffusionUrl`, `WebUiPython`, `StableDiffusionWeights`, `RembgExecutable`, `RembgModels`, `HuggingFaceCache`, and `OllamaCpuOnly`.

Set `DedicatedStableDiffusion` to `$true` only for a local AUTOMATIC1111 instance dedicated to this game. This allows the game to interrupt image generation on the server. With a shared instance, cancellation interrupts the client request and waits for the server queue status.

The local configuration file is specific to your machine. Logs for services started by the launcher are saved in `%LOCALAPPDATA%\PlatformerAI\logs`.

To reproduce the generation experiments, see [Run the batch test locally](results.md#run-the-batch-test-locally).
