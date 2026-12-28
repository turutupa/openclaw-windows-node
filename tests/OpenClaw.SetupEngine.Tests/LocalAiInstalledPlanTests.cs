using OpenClaw.Connection.LocalAi;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;
using OpenClaw.TestSupport;
using RuntimeArchitecture = System.Runtime.InteropServices.Architecture;

namespace OpenClaw.SetupEngine.Tests;

/// <summary>The setup screen's decisions about the installed model, from a real receipt on disk.</summary>
public sealed class LocalAiInstalledPlanTests
{
    private const string OldRuntimeId = "b13001-cuda13-x64";

    // Each card's total memory holds a larger profile than the one that was installed.
    [Theory]
    [InlineData(LocalModelCatalog.Inkling2MiniQ4KXlModelId, "ctx-65536-q8_0", 23_028, 21_501, "GPU-card")]
    [InlineData(LocalModelCatalog.Inkling2MiniQ4KXlModelId, "ctx-65536-q8_0", 23_028, 21_501, "cuda:GPU-card")]
    [InlineData(LocalModelCatalog.Qwen38_27BModelId, "ctx-65536-q8_0", 24_563, 23_036, "GPU-card")]
    public async Task Repair_ShowsTheRecordedProfileEverywhere(
        string modelId, string profileId, long totalMiB, long freeMiB, string receiptGpuId)
    {
        using var temp = new TempDirectory();
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(
            temp, modelId, receiptGpuId, profileId, installedRuntimeId: OldRuntimeId);
        var hardware = Card(totalMiB, freeMiB);
        Assert.NotEqual(profileId, LocalInferenceEligibility.EvaluateInstalled(hardware, modelId).Plan!.Profile.Id);

        var installed = await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, modelId);

        Assert.Equal(LlamaRuntimeCatalog.X64RuntimeId, installed!.Runtime.Id);
        LocalInferenceEligibilityResult Evaluate(string id) =>
            LocalAiInstalledPlan.Evaluate(hardware, id, installed, modelId);
        foreach (var result in new[]
            { LocalAiInstalledPlan.EvaluateAvailability(hardware, modelId, installed, modelId), Evaluate(modelId) })
        {
            Assert.Equal(LocalInferenceEligibilityStatus.Eligible, result.Status);
            Assert.Equal(profileId, result.Plan!.Profile.Id);
            Assert.True(result.ComparedWithTotal);
        }
        var listed = LocalAiInstalledPlan.AddUnlisted(
            LocalInferenceEligibility.OfferedPlans(hardware, Evaluate, modelId), installed);
        Assert.Equal(profileId, Assert.Single(listed, plan => plan.Model.Id == modelId).Profile.Id);
        // Other models are still sized as new picks.
        Assert.False(Evaluate(LocalModelCatalog.Bonsai2ModelId).ComparedWithTotal);
    }

    [Fact]
    public async Task Review_DescribesTheInstalledPlanOnlyWhileItsModelIsSelected()
    {
        using var temp = new TempDirectory();
        const string modelId = LocalModelCatalog.Qwen38_27BModelId;
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(temp, modelId, "GPU-card", "ctx-65536-q8_0");
        var config = new SetupConfig();
        config.LocalAi.Enabled = true;
        config.LocalAi.SelectedModelId = modelId;
        config.LocalAi.PinnedPlan = await LocalAiInstalledPlan.LoadAsync(temp.Path, Card(24_563, 23_036), modelId);

        Assert.Contains("64K context · Q8", SetupReviewSummaryBuilder.Build(config).LocalAiDescription);

        config.LocalAi.SelectedModelId = LocalModelCatalog.Bonsai2ModelId;
        config.LocalAi.SelectedProfileId = "ctx-8192-f16";
        var other = SetupReviewSummaryBuilder.Build(config);
        Assert.Contains("Bonsai", other.LocalAiTitle);
        Assert.Contains("8K context", other.LocalAiDescription);
    }

    // No catalog model fits this card as a new pick, but the installed custom model runs on it.
    [Fact]
    public async Task Repair_OffersASmallCustomModelWhereNoCatalogModelFits()
    {
        using var temp = new TempDirectory();
        var model = LocalCustomModel.ToModelInfo(new LocalCustomModelRecipe("owner/model-GGUF", new string('c', 40),
            "model-Q4_K_M.gguf", 1L << 30, new string('e', 64), "model-Q4_K_M", "llama", 32, 8, 128, 65_536));
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(
            temp, model.Id, "GPU-card", LocalModelCatalog.GetProfiles(model)[^1].Id, model, OldRuntimeId);
        var hardware = Card(8_000, 6_800);
        Assert.False(LocalInferenceEligibility.EvaluateForConfiguredAvailability(
            hardware, model.Id, hasInstalledReceipt: true).CanInstall);

        var installed = await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, model.Id);

        Assert.True(LocalAiInstalledPlan.EvaluateAvailability(hardware, model.Id, installed, model.Id).CanInstall);
        Assert.Equal(model.Id, Assert.Single(LocalAiInstalledPlan.AddUnlisted([], installed)).Model.Id);
        // Setup repairs a custom model on its recorded runtime.
        Assert.Equal(OldRuntimeId, installed!.Runtime.Id);
        // A rerun without a configured model does not start on it, like an unattended rerun.
        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, repairModelId: null));
    }

    // A 16 GB card with ECC on: as a new pick the installed model no longer fits, so the default is Bonsai.
    [Fact]
    public async Task Rerun_StartsOnTheInstalledModelWhileItQualifies()
    {
        using var temp = new TempDirectory();
        const string modelId = LocalModelCatalog.Inkling2MiniIq3XxsModelId;
        var hardware = Card(15_352, 13_900);
        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, repairModelId: null));
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(temp, modelId, "GPU-card", "ctx-65536-q8_0");
        Assert.Equal(LocalModelCatalog.Bonsai2ModelId, LocalInferenceEligibility.Evaluate(hardware).Plan!.Model.Id);

        var installed = await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, repairModelId: null);

        Assert.Equal(modelId, installed!.Model.Id);
        LocalInferenceEligibilityResult Evaluate(string id) =>
            LocalAiInstalledPlan.Evaluate(hardware, id, installed, repairModelId: null);
        Assert.True(Evaluate(modelId).CanOffer);
        Assert.Contains(LocalInferenceEligibility.OfferedPlans(hardware, Evaluate, modelId), plan => plan.Model.Id == modelId);
        // Whether Local AI is available still depends on the PC, not on the receipt.
        Assert.Equal(LocalModelCatalog.Bonsai2ModelId, LocalAiInstalledPlan.EvaluateAvailability(
            hardware, null, installed, repairModelId: null).Plan!.Model.Id);

        // On an RTX 3090 the picker hides this model once the larger Inkling is chosen; the way back stays.
        hardware = Card(24_575, 23_336);
        installed = await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, repairModelId: null);
        var offered = LocalInferenceEligibility.OfferedPlans(hardware, Evaluate, LocalModelCatalog.Inkling2MiniQ4KXlModelId);
        Assert.DoesNotContain(offered, plan => plan.Model.Id == modelId);
        Assert.Single(LocalAiInstalledPlan.AddUnlisted(offered, installed), plan => plan.Model.Id == modelId);

        var replaced = hardware with { Gpus = [hardware.Gpus[0] with { StableId = "GPU-new" }] };
        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, replaced, repairModelId: null));
        // Repair reports the missing card instead of moving the model to another one.
        var pinned = await LocalAiInstalledPlan.LoadAsync(temp.Path, replaced, modelId);
        Assert.Equal(LocalInferenceEligibilityFailureCode.HardwareFactsIncomplete,
            LocalAiInstalledPlan.EvaluateAvailability(replaced, modelId, pinned, modelId).FailureCode);
        var arm64 = hardware with { CpuArchitecture = RuntimeArchitecture.Arm64 };
        pinned = await LocalAiInstalledPlan.LoadAsync(temp.Path, arm64, modelId);
        Assert.Equal(LocalInferenceSelectionFailureCode.RuntimeUnavailable,
            LocalAiInstalledPlan.EvaluateAvailability(arm64, modelId, pinned, modelId).SelectionFailureCode);
    }

    [Fact]
    public async Task UnusableReceipt_FallsBackExceptWhenTheModelNeedsItsRecordedPlan()
    {
        using var temp = new TempDirectory();
        const string modelId = LocalModelCatalog.Inkling2MiniIq3XxsModelId;
        var hardware = Card(16_310, 15_042);
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(temp, modelId, "GPU-card", "ctx-65536-q8_0");
        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, LocalModelCatalog.Bonsai2ModelId));

        await File.WriteAllTextAsync(new LocalAiPaths(temp.Path).ManifestPath, "{");

        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, repairModelId: null));
        Assert.Null(await LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, modelId));
        Assert.True(LocalAiInstalledPlan.Evaluate(hardware, modelId, null, modelId).ComparedWithTotal);
        // Repair without a usable receipt still needs no download space; a new install does.
        var lowDisk = hardware with { LocalAiDiskSpace = new(1L << 30, 1L << 30, true) };
        Assert.True(LocalAiInstalledPlan.EvaluateAvailability(lowDisk, modelId, null, modelId).CanInstall);
        Assert.False(LocalAiInstalledPlan.EvaluateAvailability(lowDisk, modelId, null, repairModelId: null).CanInstall);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            LocalAiInstalledPlan.LoadAsync(temp.Path, hardware, LocalModelCatalog.NemotronBoltModelId));
    }

    // The receipt names a card that is gone. The model is sized for the new one like a new pick (its
    // total would allow F16), and the installed rules only remain when low disk space blocks that.
    [Theory]
    [InlineData(LocalModelCatalog.Qwen38_27BModelId, "ctx-65536-f16", 24_563, 23_036, 500, "ctx-65536-q8_0", false)]
    [InlineData(LocalModelCatalog.Inkling2MiniIq3XxsModelId, "ctx-65536-q8_0", 16_310, 15_042, 20, "ctx-65536-q8_0", true)]
    public async Task Preflight_ReplacedGpuSizesTheInstalledModelAsANewPick(string modelId, string installedProfileId,
        long totalMiB, long freeMiB, long diskGiB, string expectedProfileId, bool comparedWithTotal)
    {
        using var temp = new TempDirectory();
        using var logger = new SetupLogger(filePath: null, LogLevel.Trace);
        await NemotronBoltSetupAdmissionTests.SaveReceiptAsync(temp, modelId, "GPU-gone", installedProfileId);
        var config = new SetupConfig();
        config.LocalAi.Enabled = true;
        config.LocalAi.SelectedModelId = modelId;
        var context = new SetupContext(config, logger, new TransactionJournal(filePath: null),
            new CommandRunner(logger), CancellationToken.None, temp.Path, temp.Path);
        var hardware = Card(totalMiB, freeMiB) with { LocalAiDiskSpace = new(diskGiB << 30, diskGiB << 30, true) };

        var result = await new PreflightLocalAiHardwareStep(new FixedProbe(hardware))
            .ExecuteAsync(context, CancellationToken.None);

        Assert.Equal(StepOutcome.Success, result.Outcome);
        Assert.Equal(modelId, context.LocalAiEligibility!.Plan!.Model.Id);
        Assert.Equal(expectedProfileId, context.LocalAiEligibility.Plan.Profile.Id);
        Assert.Equal(comparedWithTotal, context.LocalAiEligibility.ComparedWithTotal);
    }

    private static HostHardwareInfo Card(long totalMiB, long freeMiB) =>
        new(RuntimeArchitecture.X64, 64L << 30, 48L << 30,
            [new GpuInfo(GpuVendor.Nvidia, "NVIDIA GeForce RTX", totalMiB << 20, freeMiB << 20,
                DriverVersion: "620.0", CudaMajorVersion: 13, StableId: "GPU-card")],
            false, new LocalAiDiskSpaceInfo(500L << 30, 500L << 30, true));

    private sealed class FixedProbe(HostHardwareInfo hardware) : IHostHardwareProbe
    {
        public HostHardwareInfo Probe() => hardware;
    }
}
