using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Metrics;
using UnityEngine;
using UnityEngine.Networking;

[Serializable]
public class A1111Txt2ImgRequest
{
    public string prompt;
    public string negative_prompt;
    public int steps = 20;
    public int width = 512;
    public int height = 512;
    public float cfg_scale = 7f;
    public int seed = -1;
    public string sampler_name = "DPM++ 2M";
    public string scheduler = "Karras";
    public bool tiling = false;
    public bool do_not_save_samples = true;
    public bool do_not_save_grid = true;
    public bool save_images = false;
    public A1111OverrideSettings override_settings;
    public bool override_settings_restore_afterwards = false;
}

[Serializable]
public class A1111OverrideSettings
{
    public string sd_model_checkpoint;
}

[Serializable]
public class A1111Txt2ImgResponse
{
    public string[] images;
    public string info;
}

[Serializable]
public class A1111GenerationInfo
{
    public long seed;
    public string sd_model_name;
    public string sd_model_hash;
    public string sampler_name;
    public int steps;
    public float cfg_scale;
}

public class StableDiffusion : MonoBehaviour
{
    [Serializable] private class Progress { public QueueState state; }
    [Serializable] private class QueueState { public int job_count = -1; }
    [Serializable] private class Checkpoints { public Checkpoint[] models; }
    [Serializable] private class Checkpoint { public string title; public string model_name; }

    private sealed class CancelledJob
    {
        public UnityWebRequest interrupt;
    }

    private static readonly Dictionary<string, CancelledJob> CancelledJobs = new();
    private UnityWebRequest _activeImageRequest;
    private UnityWebRequest _activeHealthRequest;
    private string _activeEndpoint;
    private string Endpoint => baseUrl.TrimEnd('/');
    public string QueueStatus { get; private set; } = "";

    internal void CancelImageRequest()
    {
        _activeHealthRequest?.Abort();
        _activeHealthRequest = null;
        if (_activeImageRequest == null) return;
        if (!_activeImageRequest.isDone)
        {
            QueueCancellation(_activeEndpoint);
            _activeImageRequest.Abort();
        }
        _activeImageRequest = null;
        _activeEndpoint = null;
    }

    private void OnDestroy() => CancelImageRequest();
    private void Awake()
    {
        string configuredUrl = Environment.GetEnvironmentVariable("PLATFORMER_SD_URL");
        if (!string.IsNullOrWhiteSpace(configuredUrl)) baseUrl = configuredUrl;
    }

    public string baseUrl = "http://127.0.0.1:7860";
    [Tooltip("Allow the global A1111 interrupt endpoint on a dedicated local server. Off for shared servers.")]
    public bool interruptDedicatedLocalServer;
    [Tooltip("Seconds to wait for a single SD response. 0 = Unity default (no limit).")]
    public int requestTimeoutSeconds = 120;
    public bool useInMemoryCache = true;

    internal static bool MatchesCheckpoint(string requested, A1111GenerationInfo actual)
    {
        if (actual == null || string.IsNullOrWhiteSpace(requested)) return true;
        int bracket = requested.LastIndexOf(" [", StringComparison.Ordinal);
        if (bracket >= 0 && requested.EndsWith("]", StringComparison.Ordinal) && !string.IsNullOrEmpty(actual.sd_model_hash))
            return string.Equals(requested.Substring(bracket + 2, requested.Length - bracket - 3),
                actual.sd_model_hash, StringComparison.OrdinalIgnoreCase);
        string name = bracket >= 0 ? requested.Substring(0, bracket) : requested;
        return string.IsNullOrWhiteSpace(actual.sd_model_name) ||
            string.Equals(name, actual.sd_model_name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(name), actual.sd_model_name, StringComparison.OrdinalIgnoreCase);
    }

    private static readonly Dictionary<string, A1111Txt2ImgResponse> RequestCache =
        new Dictionary<string, A1111Txt2ImgResponse>();

    // FIX: Allow callers to invalidate the cache when a new generation run starts,
    //      so that re-using the same prompt doesn't silently return stale textures.
    public static void ClearCache() => RequestCache.Clear();

    /// <summary>
    /// Quick reachability check — GET /sdapi/v1/progress with a 10-second coroutine timeout.
    /// Uses manual poll loop because www.timeout is unreliable in the Unity Editor.
    /// Calls onResult(true) if reachable, onResult(false) with an error message otherwise.
    /// </summary>
    public IEnumerator CheckReachable(Action<bool, string> onResult, string checkpoint = null)
    {
        using var request = UnityWebRequest.Get(Endpoint + (string.IsNullOrEmpty(checkpoint)
            ? "/sdapi/v1/progress?skip_current_image=true" : "/sdapi/v1/sd-models"));
        request.timeout = 5;
        _activeHealthRequest = request;
        yield return request.SendWebRequest();
        if (_activeHealthRequest != request) yield break;
        _activeHealthRequest = null;
        if (request.result != UnityWebRequest.Result.Success)
        {
            onResult?.Invoke(false, $"A1111 unavailable (HTTP {request.responseCode}: {request.error})");
            yield break;
        }

        if (string.IsNullOrEmpty(checkpoint))
        {
            onResult?.Invoke(true, null);
            yield break;
        }

        Checkpoints response = null;
        try { response = JsonUtility.FromJson<Checkpoints>("{\"models\":" + request.downloadHandler.text + "}"); }
        catch (ArgumentException) { }
        bool found = response?.models != null && Array.Exists(response.models, entry => entry != null &&
            (string.Equals(checkpoint, entry.model_name, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(checkpoint, entry.title, StringComparison.OrdinalIgnoreCase)));
        onResult?.Invoke(found, found ? null : $"A1111 checkpoint '{checkpoint}' is unavailable.");
    }

    private void QueueCancellation(string endpoint)
    {
        if (string.IsNullOrEmpty(endpoint) || CancelledJobs.ContainsKey(endpoint))
            return;

        var job = new CancelledJob();
        CancelledJobs.Add(endpoint, job);
        QueueStatus = "Waiting for the previous A1111 job to stop";
        bool allowInterrupt = interruptDedicatedLocalServer ||
            Environment.GetEnvironmentVariable("PLATFORMER_SD_INTERRUPT") == "1";
        if (allowInterrupt && Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.IsLoopback)
        {
            job.interrupt = UnityWebRequest.Post(endpoint + "/sdapi/v1/interrupt", "{}", "application/json");
            job.interrupt.timeout = 4;
            var request = job.interrupt;
            request.SendWebRequest().completed += _ =>
            {
                if (job.interrupt != request) return;
                if (request.result != UnityWebRequest.Result.Success)
                    Debug.LogWarning($"[SD] A1111 did not confirm the interrupt ({request.error}). Checking its queue.");
                job.interrupt = null;
                request.Dispose();
            };
        }
    }

    private IEnumerator WaitForCancelledJob(string endpoint, Action<bool> ready)
    {
        if (!CancelledJobs.TryGetValue(endpoint, out var job))
        {
            ready(true);
            yield break;
        }

        QueueStatus = "Waiting for the previous A1111 job to stop";
        float deadline = Time.realtimeSinceStartup + 18f;
        while (job.interrupt != null && !job.interrupt.isDone && Time.realtimeSinceStartup < deadline)
            yield return null;
        if (job.interrupt != null)
        {
            var request = job.interrupt;
            job.interrupt = null;
            request.Abort();
            request.Dispose();
        }

        int idlePolls = 0;
        while (Time.realtimeSinceStartup < deadline)
        {
            using var progress = UnityWebRequest.Get(endpoint + "/sdapi/v1/progress?skip_current_image=true");
            progress.timeout = 3;
            yield return progress.SendWebRequest();
            if (progress.result != UnityWebRequest.Result.Success)
                break;

            Progress response = null;
            try { response = JsonUtility.FromJson<Progress>(progress.downloadHandler.text); }
            catch (ArgumentException) { }
            idlePolls = response?.state?.job_count == 0 ? idlePolls + 1 : 0;
            if (idlePolls >= 2)
            {
                CancelledJobs.Remove(endpoint);
                QueueStatus = "";
                ready(true);
                yield break;
            }
            yield return new WaitForSecondsRealtime(0.35f);
        }
        QueueStatus = "A1111 has not confirmed that its previous job stopped";
        ready(false);
    }

    public IEnumerator Txt2Img(A1111Txt2ImgRequest req, Action<Texture2D> onDone, Action<string> onError,
                               Action<A1111GenerationInfo> onInfo = null, ImageAttempt attempt = null)
    {
        string endpoint = Endpoint;
        string json = JsonUtility.ToJson(req);
        string cacheKey = endpoint + "\n" + json;
        bool canCache = useInMemoryCache && req.seed >= 0 && !string.IsNullOrEmpty(req.override_settings?.sd_model_checkpoint);
        if (canCache && RequestCache.TryGetValue(cacheKey, out var cached))
        {
            if (attempt != null) attempt.transport = "cache";
            bool decoded = DecodeResponse(cached, onDone, onError, onInfo);
            if (attempt != null) attempt.decoded = decoded;
            yield break;
        }

        bool queueReady = false;
        yield return WaitForCancelledJob(endpoint, value => queueReady = value);
        if (!queueReady)
        {
            if (attempt != null) attempt.transport = "queue_busy";
            onError?.Invoke(QueueStatus);
            yield break;
        }
        var url = $"{endpoint}/sdapi/v1/txt2img";
        string promptPreview = req.prompt != null && req.prompt.Length > 120
            ? req.prompt.Substring(0, 120) + "…"
            : req.prompt ?? "";
        Debug.Log($"[SD] → POST {url} | {req.width}x{req.height} steps={req.steps} " +
                  $"seed={req.seed} {req.sampler_name}/{req.scheduler} model=\"{req.override_settings?.sd_model_checkpoint}\" " +
                  $"prompt=\"{promptPreview}\"");

        var body = Encoding.UTF8.GetBytes(json);

        using var www = new UnityWebRequest(url, "POST");
        www.uploadHandler   = new UploadHandlerRaw(body);
        www.downloadHandler = new DownloadHandlerBuffer();
        www.SetRequestHeader("Content-Type", "application/json");
        if (requestTimeoutSeconds > 0)
            www.timeout = requestTimeoutSeconds;

        float startTime = UnityEngine.Time.realtimeSinceStartup;
        bool  aborted   = false;
        float nextHeartbeatAt = 10f;
        _activeImageRequest = www;
        _activeEndpoint = endpoint;
        if (attempt != null)
        {
            attempt.transport = "sent";
            attempt.sent = true;
        }
        var op = www.SendWebRequest();
        while (!op.isDone)
        {
            float waitingSeconds = UnityEngine.Time.realtimeSinceStartup - startTime;
            if (requestTimeoutSeconds > 0 && waitingSeconds >= requestTimeoutSeconds)
            {
                aborted = true;
                QueueCancellation(endpoint);
                www.Abort();
                break;
            }

            if (waitingSeconds >= nextHeartbeatAt)
            {
                Debug.Log($"[SD] Still waiting for A1111 response... {waitingSeconds:F0}s elapsed");
                nextHeartbeatAt += 10f;
            }
            yield return null;
        }

        if (_activeImageRequest != www) yield break;
        _activeImageRequest = null;
        _activeEndpoint = null;
        if (attempt != null)
        {
            attempt.httpStatus = www.responseCode;
            attempt.transport = aborted ? "timeout" : www.result.ToString();
        }
        float elapsed = UnityEngine.Time.realtimeSinceStartup - startTime;
        Debug.Log($"[SD] ← Response in {elapsed:F1}s: aborted={aborted}, result={www.result}, code={www.responseCode}");

        if (aborted)
        {
            Debug.LogError($"[SD] Request TIMED OUT after {requestTimeoutSeconds}s — " +
                           $"A1111 may be overloaded or frozen. Check {baseUrl}.");
            onError?.Invoke($"SD request timed out after {requestTimeoutSeconds}s");
            yield break;
        }

        if (www.result != UnityWebRequest.Result.Success)
        {
            if (www.responseCode == 0 && www.error?.IndexOf("timed out", StringComparison.OrdinalIgnoreCase) >= 0)
                QueueCancellation(endpoint);
            string detail = www.downloadHandler?.text;
            if (!string.IsNullOrEmpty(detail) && detail.Length > 300) detail = detail.Substring(0, 300) + "...";
            Debug.LogError($"[SD] Request FAILED — {www.error} (code {www.responseCode}) | body: {detail}");
            string errMsg = $"A1111 error {www.responseCode}: {www.error}";
            onError?.Invoke(errMsg);
            yield break;
        }

        string responseBody = www.downloadHandler?.text;
        A1111Txt2ImgResponse resp;
        try
        {
            resp = JsonUtility.FromJson<A1111Txt2ImgResponse>(responseBody);
        }
        catch (Exception ex)
        {
            Debug.LogError($"[SD] Failed to parse JSON response: {ex.Message}");
            onError?.Invoke($"SD JSON parse error: {ex.Message}");
            yield break;
        }

        if (resp?.images == null || resp.images.Length == 0)
        {
            Debug.LogError("[SD] Response has no images[]!");
            onError?.Invoke("A1111 returned empty images[]");
            yield break;
        }

        bool success = DecodeResponse(resp, onDone, onError, onInfo);
        if (attempt != null) attempt.decoded = success;
        if (success && canCache && RequestCache.Count < 32)
            RequestCache[cacheKey] = resp;
    }

    private static bool DecodeResponse(A1111Txt2ImgResponse response, Action<Texture2D> onDone,
                                       Action<string> onError, Action<A1111GenerationInfo> onInfo)
    {
        Texture2D texture = null;
        A1111GenerationInfo info = null;
        try
        {
            byte[] png = Convert.FromBase64String(response.images[0]);
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            if (!texture.LoadImage(png, false))
                throw new FormatException("WebUI did not return a supported image.");
            texture.filterMode = FilterMode.Point;
        }
        catch (Exception ex)
        {
            if (texture != null) Destroy(texture);
            onError?.Invoke($"SD image decode error: {ex.Message}");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(response.info))
        {
            try { info = JsonUtility.FromJson<A1111GenerationInfo>(response.info); }
            catch (ArgumentException ex) { Debug.LogWarning($"[SD] Could not read generation metadata: {ex.Message}"); }
        }

        if (info != null)
            onInfo?.Invoke(info);
        onDone?.Invoke(texture);
        return true;
    }
}
