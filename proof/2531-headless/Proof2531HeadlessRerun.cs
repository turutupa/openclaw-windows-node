// Proof-branch-only harness for PR #2531 (never part of the PR). It drives the real Local AI setup
// steps, in the order SetupStepFactory runs them for `--config`, against fixture hardware on a
// GitHub-hosted runner that has no NVIDIA GPU:
//   PreflightLocalAiHardwareStep -> ReconcileLocalAiInstallationStep -> AcquireLocalAiRuntimeStep
//   -> AcquireLocalAiModelStep -> PersistLocalAiManifestStep
// Modes (env PROOF2531_MODE):
//   write  - the checked-out build makes its own automatic (no model id) pick for the tier and
//            writes the receipt with its own LocalAiManifestFactory and LocalAiManifestStore.
//   rerun  - loads a --config file with SetupConfig.TryLoadFromFile (as Program does) and runs the
//            step chain. The two download steps use acquirers that throw if they are called.
// Only the GPU probe, llama-server inspection and model-file hashing are stubbed: the runner has
// no NVIDIA GPU, no CUDA runtime and none of the multi-GB model files.
using System.Collections.Immutable;
using System.Security.Cryptography;
using OpenClaw.Connection.LocalAi;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;
using RuntimeArchitecture = System.Runtime.InteropServices.Architecture;

namespace OpenClaw.SetupEngine.Tests;

public class Proof2531HeadlessRerun
{
    private static string Env(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{name} is not set.");

    [Fact]
    public async Task Run()
    {
        string? mode = Environment.GetEnvironmentVariable("PROOF2531_MODE");
        if (string.IsNullOrEmpty(mode))
            return;
        string data = Path.GetFullPath(Env("PROOF2531_DATA"));
        string output = Path.GetFullPath(Env("PROOF2531_OUT"));
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(output);
        string tier = Env("PROOF2531_TIER");
        bool lowDisk = Env("PROOF2531_DISK") == "low";
        HostHardwareInfo hardware = Tier(tier, lowDisk);
        var lines = new List<string>
        {
            $"mode: {mode}",
            $"build: {OpenClaw.Shared.AppVersionInfo.DisplayVersion}",
            $"fixture hardware: {tier}, {Describe(hardware)}",
        };
        try
        {
            if (mode == "write")
                await WriteAsync(data, hardware, lines);
            else
                await RerunAsync(data, output, hardware, lines);
        }
        catch (Exception ex)
        {
            lines.Add($"ERROR: {ex.GetType().Name}: {ex.Message}");
            throw;
        }
        finally
        {
            string text = string.Join(Environment.NewLine, lines).Replace(data, "<local-data>");
            await File.WriteAllTextAsync(Path.Combine(output, $"{mode}-console.txt"), text);
            Console.WriteLine(text);
        }
    }

    private static async Task WriteAsync(string data, HostHardwareInfo hardware, List<string> lines)
    {
        using var logger = new SetupLogger(filePath: null, LogLevel.Trace);
        var config = new SetupConfig();
        config.LocalAi.Enabled = true;
        var context = new SetupContext(config, logger, new TransactionJournal(filePath: null),
            new CommandRunner(logger), CancellationToken.None, data, data);
        StepResult preflight = await new PreflightLocalAiHardwareStep(new FixedProbe(hardware))
            .ExecuteAsync(context, CancellationToken.None);
        lines.Add($"automatic pick (no SelectedModelId): {preflight.Outcome}: {preflight.Message}");
        Assert.Equal(StepOutcome.Success, preflight.Outcome);
        LocalInferencePlan plan = context.LocalAiEligibility!.Plan!;
        string gpuId = context.LocalAiEligibility.SelectedGpu!.StableId!;
        lines.Add($"  model={plan.Model.Id} profile={plan.Profile.Id} runtime={plan.Runtime.Id} gpu={gpuId}");

        var paths = new LocalAiPaths(data);
        Assert.True(LocalAiPathPolicy.TryResolve(data, LlamaRuntimeInstaller.Component(plan.Runtime),
            out LocalAiSetupPaths setupPaths, out string pathError), pathError);
        var source = (HuggingFaceRevisionSource)plan.Model.Weights.Source;
        Assert.True(LocalAiPathPolicy.TryGetModelPaths(setupPaths, source.RepositoryId, source.RevisionSha,
            plan.Model.Weights.RelativePath, out string legacyModelPath, out _, out pathError), pathError);
        string cache = Path.Combine(data, "hf-cache");
        string Snapshot(PinnedArtifact artifact)
        {
            var origin = (HuggingFaceRevisionSource)artifact.Source;
            Assert.True(HuggingFaceHubCache.TryGetSnapshotPaths(cache, origin.RepositoryId, origin.RevisionSha,
                artifact.RelativePath, out var path, out _, out var error), error);
            return path;
        }
        ImmutableArray<LocalAiAssetReceipt> runtimeAssets = plan.Runtime.Artifacts.Select(artifact => new LocalAiAssetReceipt
        {
            FileName = Path.GetFileName(artifact.RelativePath), SourceUrl = artifact.DownloadUri.AbsoluteUri,
            SizeBytes = artifact.SizeBytes, Sha256 = artifact.Sha256.Value,
        }).ToImmutableArray();
        LocalAiInstallManifest manifest = LocalAiManifestFactory.Create(
            paths, plan, gpuId, config.LocalAi.Port, plan.Runtime.ReleaseTag, plan.Runtime.Id,
            LocalAiManifestFactory.ArchitectureName(plan.Runtime.Architecture),
            Path.GetRelativePath(paths.RootDirectory, Path.Combine(setupPaths.InstallDirectory, LlamaRuntimeCatalog.ServerExecutableName)),
            runtimeAssets,
            new HuggingFaceModelInstallResult(Snapshot(plan.Model.Weights), cache,
                HuggingFaceModelInstallDisposition.Downloaded, true, legacyModelPath),
            LocalModelCatalog.AdditionalArtifacts(plan.Model).Select(artifact =>
                new HuggingFaceAdditionalAssetInstallResult(Snapshot(artifact), cache,
                    HuggingFaceModelInstallDisposition.Downloaded, true)).ToImmutableArray());
        // Receipts written by older builds record the GPU as "cuda:<id>"; the reconciler migrates them.
        if (Environment.GetEnvironmentVariable("PROOF2531_LEGACY_GPU_ID") == "1")
        {
            manifest = manifest with { SelectedGpuId = "cuda:" + gpuId };
            lines.Add($"  receipt GPU ID rewritten to the legacy form: {manifest.SelectedGpuId}");
        }
        await new LocalAiManifestStore(paths).SaveAsync(manifest);
        lines.Add($"receipt written by this build: {Path.GetRelativePath(data, paths.ManifestPath)} " +
            $"schema={manifest.SchemaVersion} sha256={Hash(paths.ManifestPath)}");
    }

    private static async Task RerunAsync(string data, string output, HostHardwareInfo hardware, List<string> lines)
    {
        string configPath = Env("PROOF2531_CONFIG");
        lines.Add($"--config: {Path.GetFileName(configPath)}");
        lines.AddRange((await File.ReadAllLinesAsync(configPath)).Select(line => "  " + line));
        Assert.True(SetupConfig.TryLoadFromFile(configPath, out SetupConfig? config, out string? configError), configError);
        Assert.True(config.LocalAi.Enabled);
        lines.Add($"SelectedModelId: {config.LocalAi.SelectedModelId ?? "(none: automatic pick)"}");

        var paths = new LocalAiPaths(data);
        LocalAiResolvedInstall installed = (await new LocalAiManifestStore(paths).LoadAsync())!;
        string before = Hash(paths.ManifestPath);
        lines.Add($"installed receipt before: model={installed.Manifest.ModelCatalogId} context={installed.Manifest.ContextLength} " +
            $"runtime={installed.Manifest.RuntimeId} arch={installed.Manifest.Architecture} gpu={installed.Manifest.SelectedGpuId} " +
            $"schema={installed.Manifest.SchemaVersion} sha256={before}");

        string logPath = Path.Combine(output, "rerun-setup-log.jsonl");
        using (var logger = new SetupLogger(logPath, LogLevel.Trace))
        {
            var context = new SetupContext(config, logger, new TransactionJournal(filePath: null),
                new CommandRunner(logger), CancellationToken.None, data, data);
            var runtimeAcquirer = new NoDownloadRuntimeAcquirer();
            var modelAcquirer = new NoDownloadModelAcquirer();
            var pipeline = new SetupPipeline(
            [
                new PreflightLocalAiHardwareStep(new FixedProbe(hardware)),
                new ReconcileLocalAiInstallationStep(new LocalAiInstallReconciler(
                    new PresentRuntimeInspector(), new MatchingModelFiles())),
                new AcquireLocalAiRuntimeStep(runtimeAcquirer),
                new AcquireLocalAiModelStep(modelAcquirer),
                new PersistLocalAiManifestStep(),
            ]);
            pipeline.StepProgress += (_, e) =>
            {
                if (e.Outcome is { } outcome)
                    lines.Add($"  {outcome,-14} {e.DisplayName}");
            };
            lines.Add("steps:");
            PipelineResult result = await pipeline.RunAsync(context);
            lines.Add($"pipeline: {result.Outcome}{(result.Message is { Length: > 0 } m ? ": " + m : "")}");
            if (context.LocalAiEligibility?.Plan is { } plan)
            {
                lines.Add($"selected: model={plan.Model.Id} ({plan.Model.DisplayName}) profile={plan.Profile.Id} " +
                    $"context={plan.Profile.ContextTokens} runtime={plan.Runtime.Id} origin={plan.ModelSelectionOrigin} " +
                    $"gpu={context.LocalAiEligibility.SelectedGpu?.StableId}");
            }
            lines.Add($"reused receipt: {context.LocalAiResolvedInstall?.Manifest.ModelCatalogId ?? "(none)"}");
            lines.Add($"runtime downloads requested: {runtimeAcquirer.Calls}, model downloads requested: {modelAcquirer.Calls}, " +
                $"removals: {modelAcquirer.Removals + runtimeAcquirer.Removals}");
            string after = Hash(paths.ManifestPath);
            LocalAiInstallManifest afterManifest = (await new LocalAiManifestStore(paths).LoadAsync())!.Manifest;
            lines.Add($"receipt after: model={afterManifest.ModelCatalogId} context={afterManifest.ContextLength} " +
                $"gpu={afterManifest.SelectedGpuId} sha256={after} ({(after == before ? "unchanged" : "changed")})");
            File.Copy(paths.ManifestPath, Path.Combine(output, "receipt.json"), overwrite: true);

            string expected = Env("PROOF2531_EXPECT_MODEL");
            Assert.Equal(PipelineOutcome.Success, result.Outcome);
            Assert.Equal(expected, context.LocalAiEligibility!.Plan!.Model.Id);
            Assert.Equal(expected, context.LocalAiResolvedInstall!.Manifest.ModelCatalogId);
            Assert.Equal(0, runtimeAcquirer.Calls + modelAcquirer.Calls);
            Assert.Equal(installed.Manifest.ModelAsset, afterManifest.ModelAsset);
            Assert.Equal(installed.Manifest.ContextLength, afterManifest.ContextLength);
            // A legacy "cuda:" GPU ID is the one field the reconciler rewrites (its existing migration).
            if (installed.Manifest.SelectedGpuId.StartsWith("cuda:", StringComparison.Ordinal))
                Assert.Equal(installed.Manifest.SelectedGpuId["cuda:".Length..], afterManifest.SelectedGpuId);
            else
                Assert.Equal(before, after);
        }
    }

    private static HostHardwareInfo Tier(string tier, bool lowDisk)
    {
        // Low: 20 GiB free where the runtime and the model cache share one volume, below Inkling's
        // fresh-install floor (2 x 12 GiB). Ample: 500 GiB on separate volumes.
        var disk = lowDisk
            ? new LocalAiDiskSpaceInfo(20L << 30, 20L << 30, SharesVolume: true)
            : new LocalAiDiskSpaceInfo(500L << 30, 500L << 30, false);
        return tier switch
        {
            "x64-16gib" => new HostHardwareInfo(RuntimeArchitecture.X64, 64L << 30, 48L << 30,
                [new GpuInfo(GpuVendor.Nvidia, "NVIDIA GeForce RTX 5080", 16L << 30, 16L << 30,
                    DriverVersion: "620.0", CudaMajorVersion: 13, StableId: "GPU-discrete")], false, disk),
            // The same PC after a 24 GiB card is added beside the 16 GiB one.
            "x64-16gib+24gib" => Tier("x64-16gib", lowDisk) is var pc
                ? pc with
                {
                    Gpus = [.. pc.Gpus, new GpuInfo(GpuVendor.Nvidia, "NVIDIA GeForce RTX 4090", 24L << 30, 24L << 30,
                        DriverVersion: "620.0", CudaMajorVersion: 13, StableId: "GPU-added")],
                }
                : throw new InvalidOperationException(),
            "spark-32gb" => new HostHardwareInfo(RuntimeArchitecture.Arm64, 32L << 30, 20L << 30,
                [new GpuInfo(GpuVendor.Nvidia, "NVIDIA RTX Spark N1X", 30L << 30, 28L << 30,
                    CudaMajorVersion: 13, StableId: "GPU-spark")], false, disk),
            _ => throw new InvalidOperationException($"Unknown tier {tier}."),
        };
    }

    private static string Describe(HostHardwareInfo hardware)
    {
        string gpus = string.Join(" + ", hardware.Gpus.Select(gpu => $"{gpu.Name} {gpu.GpuVisibleMemoryBytes >> 30} GiB ({gpu.StableId})"));
        LocalAiDiskSpaceInfo disk = hardware.LocalAiDiskSpace!;
        return $"{hardware.CpuArchitecture}, {gpus}, " +
            $"disk free {disk.AvailableBytes >> 30} GiB{(disk.SharesVolume ? " (shared volume)" : "")}";
    }

    private static string Hash(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))[..16];

    private sealed class FixedProbe(HostHardwareInfo hardware) : IHostHardwareProbe
    {
        public HostHardwareInfo Probe() => hardware;
    }

    private sealed class PresentRuntimeInspector : ILlamaRuntimeInspector
    {
        public Task<LlamaRuntimeInspection> InspectAsync(string installDirectory, LlamaRuntimeVariant runtime,
            CancellationToken cancellationToken) => Task.FromResult(new LlamaRuntimeInspection(true, null));
    }

    private sealed class MatchingModelFiles : ILocalAiModelFileVerifier
    {
        public Task<bool> VerifyActiveAsync(LocalAiResolvedInstall install, PinnedArtifact artifact,
            CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> VerifyLegacyCompatibilityAsync(LocalAiResolvedInstall install, LocalAiPaths paths,
            PinnedArtifact artifact, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> VerifyAdditionalAssetAsync(LocalAiResolvedInstall install, string cachedAssetPath,
            PinnedArtifact artifact, CancellationToken cancellationToken) => Task.FromResult(true);
    }

    private sealed class NoDownloadRuntimeAcquirer : ILlamaRuntimeAcquirer
    {
        public int Calls { get; private set; }
        public int Removals { get; private set; }

        public Task<LlamaRuntimeInstallResult> InstallAsync(string localDataDirectory, LlamaRuntimeVariant runtime,
            IProgress<LocalAiArtifactInstallProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            throw new IOException($"Proof: setup asked to download llama-server {runtime.Id}.");
        }

        public void RemoveInstalledRuntime(string localDataDirectory, LlamaRuntimeInstallResult install) => Removals++;
    }

    private sealed class NoDownloadModelAcquirer : IHuggingFaceModelAcquirer
    {
        public int Calls { get; private set; }
        public int Removals { get; private set; }

        public Task<HuggingFaceModelInstallResult> InstallAsync(string localDataDirectory, LocalAiComponentIdentity component,
            LocalModelInfo model, IProgress<HuggingFaceModelInstallProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            throw new IOException($"Proof: setup asked to download {model.Id}.");
        }

        public Task<HuggingFaceAdditionalAssetInstallResult> InstallAdditionalAssetAsync(string localDataDirectory,
            PinnedArtifact artifact, IProgress<HuggingFaceModelInstallProgress>? progress, CancellationToken cancellationToken)
        {
            Calls++;
            throw new IOException($"Proof: setup asked to download {artifact.RelativePath}.");
        }

        public void RemoveInstalledModel(string localDataDirectory, HuggingFaceModelInstallResult install) => Removals++;

        public void RemovePartialModel(string localDataDirectory, LocalAiComponentIdentity component, LocalModelInfo model) =>
            Removals++;
    }
}
