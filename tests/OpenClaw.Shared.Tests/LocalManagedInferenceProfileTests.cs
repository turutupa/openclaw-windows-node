using RuntimeArchitecture = System.Runtime.InteropServices.Architecture;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;

namespace OpenClaw.Shared.Tests;

public sealed class LocalManagedInferenceProfileTests
{
    private const long MiB = 1024L * 1024;
    private const long GiB = 1024L * MiB;

    [Fact]
    public void EightGiB_SelectsPairedLowMemoryProfile()
    {
        // Windows reports slightly less than 16 GiB of system RAM on a 16 GB PC.
        var result = LocalInferenceEligibility.Evaluate(Hardware(8, ram: 15));
        Assert.True(result.CanInstall);
        Assert.Equal(LocalModelCatalog.Bonsai2ModelId, result.Plan!.Model.Id);
        Assert.Equal(BonsaiRuntimeCatalog.X64, result.Plan.Runtime);
        Assert.Equal(8192, result.Plan.Profile.ContextTokens);
        Assert.Equal(7_221_717_344L, result.RequiredTotalMemoryBytes);
        Assert.Equal(SpeculativeDecodingMode.None, result.Plan.Model.Recipe.SpeculativeDecoding);
        Assert.NotNull(LocalInferenceProfileRecommendation.From(result));
    }

    /// <summary>
    /// CUDA total and free memory read on idle Windows cards. The free reading, a low reading and a
    /// missing one must all give the card the same default.
    /// </summary>
    [Theory]
    [InlineData("RTX 5060 Laptop", 8_150, 7_043, LocalModelCatalog.Bonsai2ModelId, "ctx-8192-f16")]
    [InlineData("RTX 4060", 8_187, 7_107, LocalModelCatalog.Bonsai2ModelId, "ctx-8192-f16")]
    [InlineData("RTX PRO 3000 Laptop", 12_227, 11_042, LocalModelCatalog.Bonsai2ModelId, "ctx-8192-f16")]
    [InlineData("RTX 3060", 12_287, 11_245, LocalModelCatalog.Bonsai2ModelId, "ctx-8192-f16")]
    [InlineData("RTX 5060 Ti", 16_310, 15_042, LocalModelCatalog.Inkling2MiniIq3XxsModelId, "ctx-65536-q8_0")]
    [InlineData("RTX 4090 Laptop", 16_375, 15_046, LocalModelCatalog.Inkling2MiniIq3XxsModelId, "ctx-65536-q8_0")]
    [InlineData("RTX 4090 with ECC", 23_028, 21_501, LocalModelCatalog.Inkling2MiniQ4KXlModelId, "ctx-65536-q8_0")]
    [InlineData("RTX 4090", 24_563, 23_036, LocalModelCatalog.Inkling2MiniQ4KXlModelId, "ctx-131072-q8_0")]
    [InlineData("RTX 3090", 24_575, 23_336, LocalModelCatalog.Inkling2MiniQ4KXlModelId, "ctx-131072-q8_0")]
    [InlineData("RTX 5090", 32_606, 30_841, LocalModelCatalog.Qwen4_35BModelId, "ctx-196608-f16")]
    public void RealCards_GetTheDefaultTheirUsableMemoryHolds(
        string name, long totalMiB, long freeMiB, string expectedModel, string expectedProfile)
    {
        long total = totalMiB * MiB;
        long floor = total - GiB - total / 40;
        foreach ((long? free, long usable) in new (long?, long)[]
            { (freeMiB * MiB, freeMiB * MiB), (512 * MiB, floor), (null, floor), (total + MiB, total) })
        {
            var result = LocalInferenceEligibility.Evaluate(Card(name, total, free));
            Assert.Equal(LocalInferenceEligibilityStatus.Eligible, result.Status);
            Assert.Equal(usable, result.UsableMemoryBytes);
            Assert.InRange(result.RequiredTotalMemoryBytes, 1, usable);
            if (usable == total)
                continue; // Not a real reading: it only proves the cap.
            Assert.Equal(expectedModel, result.Plan!.Model.Id);
            Assert.Equal(expectedProfile, result.Plan.Profile.Id);
        }
    }

    [Fact]
    public void InstalledModel_StaysQualifiedWhereANewPickNoLongerFits()
    {
        const string modelId = LocalModelCatalog.Qwen4_35B_Iq4XsModelId;
        var hardware = Card("RTX 4090", 24_563 * MiB, 23_036 * MiB);

        var fresh = LocalInferenceEligibility.Evaluate(hardware, modelId);
        Assert.Equal(LocalInferenceEligibilityFailureCode.InsufficientGpuMemory, fresh.FailureCode);
        Assert.Equal(23_036 * MiB, fresh.UsableMemoryBytes);
        Assert.Equal("LocalAi_Reason_InsufficientGpuMemory",
            LocalInferenceEligibilityDiagnostics.GetUnavailableReason(fresh).InsufficientGpuMemoryResourceKey);
        // The message must not call the card's total "usable".
        var tooLarge = LocalInferenceEligibility.EvaluateInstalled(Card("RTX 5060 Ti", 16_310 * MiB, 15_042 * MiB), modelId);
        Assert.Equal(16_310 * MiB, tooLarge.UsableMemoryBytes);
        Assert.Equal("LocalAi_Reason_InsufficientGpuMemory_Total",
            LocalInferenceEligibilityDiagnostics.GetUnavailableReason(tooLarge).InsufficientGpuMemoryResourceKey);
        // RTX Spark compares a new pick with total memory too.
        var spark = LocalInferenceEligibility.Evaluate(Card("NVIDIA RTX Spark N1X", 12 * GiB, 11 * GiB), modelId);
        Assert.Equal(LocalInferenceEligibilityFailureCode.InsufficientGpuMemory, spark.FailureCode);
        Assert.Equal(12 * GiB, spark.UsableMemoryBytes);
        Assert.Equal("LocalAi_Reason_InsufficientGpuMemory_Total",
            LocalInferenceEligibilityDiagnostics.GetUnavailableReason(spark).InsufficientGpuMemoryResourceKey);

        var installed= LocalInferenceEligibility.EvaluateInstalled(hardware, modelId);
        foreach (var result in new[] { installed, LocalInferenceEligibility.EvaluateRecordedProfile(hardware, installed.Plan!) })
        {
            Assert.Equal(LocalInferenceEligibilityStatus.Eligible, result.Status);
            Assert.Equal(24_563 * MiB, result.UsableMemoryBytes);
        }

        // An installed model also keeps the larger profile that total memory gave it.
        Assert.Equal("ctx-65536-f16", LocalInferenceEligibility.EvaluateInstalled(
            hardware, LocalModelCatalog.Qwen38_27BModelId).Plan!.Profile.Id);
        Assert.Equal("ctx-65536-q8_0", LocalInferenceEligibility.Evaluate(
            hardware, LocalModelCatalog.Qwen38_27BModelId).Plan!.Profile.Id);

        // The repair picker evaluates only the installed model this way, so it stays in the list.
        Assert.DoesNotContain(LocalInferenceEligibility.OfferedPlans(
            hardware, id => LocalInferenceEligibility.Evaluate(hardware, id), modelId), plan => plan.Model.Id == modelId);
        Assert.Contains(LocalInferenceEligibility.OfferedPlans(hardware, id => id == modelId
            ? LocalInferenceEligibility.EvaluateInstalled(hardware, id)
            : LocalInferenceEligibility.Evaluate(hardware, id), modelId), plan => plan.Model.Id == modelId);
    }

    [Fact]
    public void MultipleGpus_PreferTheIdleCardOverALargerBusyOne()
    {
        var busy = Card("RTX 5090", 32_606 * MiB, 2_000 * MiB).Gpus[0] with { StableId = "GPU-busy" };
        var idle = Card("RTX 5060 Ti", 16_310 * MiB, 15_042 * MiB);
        var result = LocalInferenceEligibility.Evaluate(
            idle with { Gpus = [busy, idle.Gpus[0]] }, LocalModelCatalog.Bonsai2ModelId);
        Assert.Equal("RTX 5060 Ti", result.SelectedGpu!.Name);
    }

    [Fact]
    public void LargeGpu_PrefersExistingQwenProfile()
    {
        // A 96 GiB x64 GPU gets the unsloth Qwen4 recipe, and that is not explained as a step down.
        var result = LocalInferenceEligibility.Evaluate(Hardware(96, disk: 100));
        Assert.Equal(LocalModelCatalog.Qwen4_35B_UnslothModelId, result.Plan!.Model.Id);
        Assert.Equal("llama.cpp", result.Plan.Runtime.Family);
        Assert.Null(LocalInferenceProfileRecommendation.From(result));
    }

    [Fact]
    public void BusyGpu_DoesNotDowngradeProfile()
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(8, freeVram: 1));
        Assert.Equal(LocalInferenceEligibilityStatus.Eligible, result.Status);
        Assert.Equal(LocalModelCatalog.Bonsai2ModelId, result.Plan!.Model.Id);
    }

    [Theory]
    [InlineData(6, 32, 20, LocalInferenceEligibilityFailureCode.InsufficientGpuMemory)]
    [InlineData(8, 14, 20, LocalInferenceEligibilityFailureCode.InsufficientSystemMemory)]
    [InlineData(8, 32, 4, LocalInferenceEligibilityFailureCode.InsufficientDiskSpace)]
    public void NoCandidateFits_ReportsLimitingResource(int vram, int ram, int disk,
        LocalInferenceEligibilityFailureCode expected)
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(vram, ram, disk));
        Assert.False(result.CanInstall);
        Assert.Equal(expected, result.FailureCode);
        Assert.Null(LocalInferenceProfileRecommendation.From(result));
    }

    [Fact]
    public void MissingResourceFacts_AreRetryable()
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(8) with { LocalAiDiskSpace = null });
        Assert.Equal(LocalInferenceEligibilityFailureCode.HardwareFactsIncomplete, result.FailureCode);
    }

    [Fact]
    public void InstalledProfile_DoesNotRequireDownloadSpaceAgain()
    {
        var result = LocalInferenceEligibility.EvaluateInstalled(
            Hardware(8, disk: 0), LocalModelCatalog.Bonsai2ModelId);
        Assert.True(result.CanInstall);
        Assert.Equal(0, result.RequiredDiskBytes);
        Assert.True(LocalInferenceEligibility.EvaluateForConfiguredAvailability(
            Hardware(8, disk: 0), LocalModelCatalog.Bonsai2ModelId, hasInstalledReceipt: true).CanInstall);
    }

    [Fact]
    public void ExplicitOversizedModel_IsNotSilentlyReplaced()
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(8), LocalModelCatalog.Default.Id);
        Assert.False(result.CanInstall);
        Assert.Equal(LocalModelCatalog.Default.Id, result.Plan!.Model.Id);
    }

    [Fact]
    public void UnsupportedArchitecture_DoesNotPairBonsaiWithStockRuntime()
    {
        var result = LocalInferenceEligibility.Evaluate(
            Hardware(8) with { CpuArchitecture = RuntimeArchitecture.Arm64 }, LocalModelCatalog.Bonsai2ModelId);
        Assert.Equal(LocalInferenceSelectionFailureCode.RuntimeUnavailable, result.SelectionFailureCode);
    }

    [Fact]
    public void OtherVendors_AreNotOfferedCudaProfile()
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(8) with
        {
            Gpus = [new GpuInfo(GpuVendor.Amd, "AMD", 8 * GiB, 8 * GiB, CudaMajorVersion: 13, StableId: "GPU-amd")]
        });
        Assert.False(result.CanInstall);
    }

    [Theory]
    [InlineData(true, 8, 8, false, 16)]
    [InlineData(true, 16, 16, true, 16)]
    [InlineData(false, 8, 8, true, 8)]
    [InlineData(false, 8, 4, false, 8)]
    [InlineData(false, 4, 8, false, 8)]
    public void InstallationSpace_AccountsForBothDestinations(bool sharesVolume, int runtimeFree,
        int cacheFree, bool canInstall, int required)
    {
        var result = LocalInferenceEligibility.Evaluate(Hardware(8) with
        { LocalAiDiskSpace = new(runtimeFree * GiB, cacheFree * GiB, sharesVolume) });
        Assert.Equal(canInstall, result.CanInstall);
        Assert.Equal(required * GiB, result.RequiredDiskBytes);
        Assert.Equal(Math.Min(runtimeFree, cacheFree) * GiB, result.AvailableDiskBytes);
        if (!canInstall)
            Assert.Equal(LocalInferenceEligibilityFailureCode.InsufficientDiskSpace, result.FailureCode);
    }

    [Fact]
    public void InstalledAvailability_WithoutDiskFacts_RemainsRepairable()
    {
        var hardware = Hardware(8) with { LocalAiDiskSpace = null };
        Assert.Equal(LocalInferenceEligibilityFailureCode.HardwareFactsIncomplete,
            LocalInferenceEligibility.Evaluate(hardware).FailureCode);
        Assert.True(LocalInferenceEligibility.EvaluateForConfiguredAvailability(
            hardware, LocalModelCatalog.Bonsai2ModelId, hasInstalledReceipt: true).CanInstall);
    }

    private static HostHardwareInfo Card(string name, long total, long? free) =>
        new(RuntimeArchitecture.X64, 64 * GiB, 48 * GiB,
            [new GpuInfo(GpuVendor.Nvidia, name, total, free, CudaMajorVersion: 13, StableId: "GPU-card")],
            false, new(500 * GiB, 500 * GiB, true));

    internal static HostHardwareInfo Hardware(int vram, int ram = 32, int disk = 20, int? freeVram = null) =>
        new(RuntimeArchitecture.X64, ram * GiB, ram * GiB,
            [new GpuInfo(GpuVendor.Nvidia, "NVIDIA RTX 4060", vram * GiB, (freeVram ?? vram) * GiB,
                CudaMajorVersion: 13, StableId: "GPU-synthetic-4060")], false, new(disk * GiB, disk * GiB, true));
}
