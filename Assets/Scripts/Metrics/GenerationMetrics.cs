using System;
using System.Collections.Generic;
namespace Metrics
{
    [Serializable]
    public class ImageAttempt
    {
        public string asset;
        public int seed;
        public string checkpoint;
        public string scheduler;
        public string sampler;
        public int steps;
        public float cfg;
        public int width;
        public int height;
        public string prompt;
        public string negativePrompt;
        public A1111GenerationInfo actual;
        public long httpStatus;
        public string transport;
        public bool sent;
        public bool decoded;
        public bool accepted;
        public string maskMethod;
        public float seconds;
        public float foregroundCoverage;
        public float translucentEdgeCoverage;
        public string rejection;
    }

    [Serializable]
    public class AssetResult
    {
        public string asset;
        public string source;
    }

    /// <summary>
    /// Per-run generation metrics collected by <see cref="AiLevelPipeline"/>.
    /// Stored in <see cref="LevelBundle.metrics"/> and consumed by
    /// <see cref="AiGenerationTestRunner"/> for CSV export.
    /// </summary>
    [Serializable]
    public class GenerationMetrics
    {
        public string theme;
        public int levelIndex;
        public int runSeed;
        public string promptVersion;
        public string plannerModel;
        public string imageProfile;
        public List<ImageAttempt> imageAttempts = new List<ImageAttempt>();
        public List<AssetResult> assets = new List<AssetResult>();

        public bool usedFallbackPlan;
        public bool backendAvailable;
        public string backendError;
        public bool cancelled;
        public bool bundleComplete;
        public bool bundlePlayable;
        public int acceptedModelAssets;
        public int httpResponses;
        public bool generationSucceeded;
        public string errorMessage;

        public float planSeconds;
        public float backgroundSeconds;
        public float terrainSeconds;
        public float playerSeconds;
        public float groundEnemySeconds;
        public float flyingEnemySeconds;
        public float shootingEnemySeconds;
        public float bossSeconds;
        public float projectileSeconds;
        public float pickupSeconds;
        public float totalGenerationSeconds;

        public bool backgroundOk;
        public bool terrainOk;
        public bool playerOk;
        public bool groundEnemyOk;
        public bool flyingEnemyOk;
        public bool shootingEnemyOk;
        public bool bossOk;
        public bool projectileOk;
        public bool pickupOk;

        public bool terrainFallbackUsed;
        public bool playerFallbackUsed;
        public bool groundEnemyFallbackUsed;
        public bool flyingEnemyFallbackUsed;
        public bool shootingEnemyFallbackUsed;
        public bool bossFallbackUsed;
        public bool projectileFallbackUsed;
        public bool pickupFallbackUsed;

        public int terrainRetryCount;
        public int playerRetryCount;
        public int spriteRetryCount;
        public int fallbackCount;
    }
}
