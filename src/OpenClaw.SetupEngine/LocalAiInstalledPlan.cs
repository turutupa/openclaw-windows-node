// <summary>
// Reads the installed model's plan from the receipt and decides how the setup screen evaluates models.
// A repair passes the model it is pinned to as repairModelId; any other setup run passes null.
// Usage:
//   LocalInferencePlan? installed = await LocalAiInstalledPlan.LoadAsync(localDataDir, hardware, repairModelId);
//   var result = LocalAiInstalledPlan.Evaluate(hardware, modelId, installed, repairModelId);
// </summary>

using OpenClaw.Connection.LocalAi;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;

namespace OpenClaw.SetupEngine;

/// <summary>Evaluates the installed model on its recorded plan and every other model as a new pick.</summary>
internal static class LocalAiInstalledPlan
{
    /// <summary>
    /// The recorded plan that setup would keep. Outside repair, that is a catalog model that still
    /// qualifies here. Null means that setup evaluates the model without a receipt.
    /// </summary>
    public static async Task<LocalInferencePlan?> LoadAsync(
        string localDataDir, HostHardwareInfo hardware, string? repairModelId)
    {
        bool keepsRuntime = LocalModelCatalog.RequiresRecordedProfile(repairModelId);
        try
        {
            var install = await new LocalAiManifestStore(new LocalAiPaths(localDataDir)).LoadAsync();
            if (install is null || (repairModelId is not null && !IsSame(install.Manifest.ModelCatalogId, repairModelId)))
                return null;
            LocalInferencePlan plan = LlamaServerRouterConfiguration.ResolveInstalledPlan(install);
            // Like preflight: Bolt and custom models keep their runtime, and another architecture never qualifies.
            if (!keepsRuntime && hardware.CpuArchitecture == plan.Runtime.Architecture &&
                LlamaRuntimeCatalog.Find(hardware.CpuArchitecture, plan.Model.RuntimeFamily) is { } runtime)
                plan = PreflightLocalAiHardwareStep.WithCurrentRuntime(plan, runtime, install.Manifest.SelectedGpuId);
            return repairModelId is not null || (!LocalModelCatalog.RequiresRecordedProfile(plan.Model.Id) &&
                LocalInferenceEligibility.EvaluateRecordedProfile(hardware, plan).CanOffer) ? plan : null;
        }
        catch (Exception ex) when (!keepsRuntime && ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null; // Preflight reports the unreadable receipt.
        }
    }

    /// <summary>Whether Local AI is available at all: a repair depends only on its recorded plan.</summary>
    public static LocalInferenceEligibilityResult EvaluateAvailability(
        HostHardwareInfo hardware, string? configuredModelId, LocalInferencePlan? installed, string? repairModelId) =>
        installed is not null && repairModelId is not null
            ? LocalInferenceEligibility.EvaluateRecordedProfile(hardware, installed)
            : LocalInferenceEligibility.EvaluateForConfiguredAvailability(
                hardware, configuredModelId, hasInstalledReceipt: repairModelId is not null);

    public static LocalInferenceEligibilityResult Evaluate(
        HostHardwareInfo hardware, string modelId, LocalInferencePlan? installed, string? repairModelId) =>
        IsSame(installed?.Model.Id, modelId) ? LocalInferenceEligibility.EvaluateRecordedProfile(hardware, installed!)
            : IsSame(repairModelId, modelId) ? LocalInferenceEligibility.EvaluateInstalled(hardware, modelId)
            : LocalInferenceEligibility.Evaluate(hardware, modelId);

    /// <summary>
    /// Adds the installed model to the picker when it is not offered: a custom or retired model, or one
    /// the offer policy hides after another model was selected. The user can then always go back to it.
    /// </summary>
    public static IEnumerable<LocalInferencePlan> AddUnlisted(
        IReadOnlyList<LocalInferencePlan> offered, LocalInferencePlan? installed) =>
        installed is null || offered.Any(plan => IsSame(plan.Model.Id, installed.Model.Id)) ? offered : offered.Prepend(installed);

    private static bool IsSame(string? left, string? right) =>
        left is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
