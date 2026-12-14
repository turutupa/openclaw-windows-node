using Microsoft.UI.Xaml;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using OpenClaw.Connection;
using OpenClaw.Connection.LocalAi;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;
using OpenClaw.TestSupport;
using OpenClawTray.Pages;
using OpenClawTray.Presentation;
using OpenClawTray.Presentation.Adapters;
using OpenClawTray.Services;
using System.Runtime.InteropServices;
using Xunit.Abstractions;

namespace OpenClaw.Tray.UITests;

/// <summary>
/// Local-only (not committed): trimmed from PR #2531 because the Bonsai16GiB row of
/// LocalAiHardwareProfileTests.LocalAiPage_RecommendsTheInklingTierBesideOtherModels covers the
/// same installed-Bonsai Settings state. Helpers are copied from LocalAiHardwareProfileTests.
/// </summary>
[Collection(UICollection.Name)]
[Trait("Category", "NativeOnboardingProof")]
public sealed class LocalAiInklingBonsaiKeptLocalTests(UIThreadFixture ui, ITestOutputHelper output)
{
    // A PC that already runs Bonsai 2 on a 16 GiB card keeps it: Settings lists it as the
    // current selection beside the Inkling recommendation instead of dropping it.
    [Theory]
    [InlineData(ElementTheme.Light)]
    [InlineData(ElementTheme.Dark)]
    public async Task LocalAiPage_KeepsAnInstalledBonsaiOnThe16GiBTier(ElementTheme theme)
    {
        OnboardingNativeProof.AssertIsolatedRoots();
        await ui.ResetContainerAsync();
        var hardware = new HostHardwareInfo(Architecture.X64, 64L << 30, 48L << 30,
            [new GpuInfo(GpuVendor.Nvidia, "Synthetic RTX 5080", 16L << 30, 16L << 30,
                DriverVersion: "616.30", CudaMajorVersion: 13, StableId: "synthetic-inkling-proof")],
            false, new LocalAiDiskSpaceInfo(500L << 30, 500L << 30, false));
        LocalInferencePlan installed = LocalInferenceEligibility.EvaluateInstalled(hardware, LocalModelCatalog.Bonsai2ModelId).Plan
            ?? throw new InvalidOperationException("Bonsai 2 does not qualify on the 16 GiB fixture.");
        await ui.RunOnUIAsync(async () =>
        {
            var originalSize = ui.TestWindow.AppWindow.Size;
            var originalPosition = ui.TestWindow.AppWindow.Position;
            FitWindow(ui.TestWindow);
            var now = DateTimeOffset.UtcNow;
            var runtime = new InertRuntime
            {
                Snapshot = new(LocalAiRuntimeState.Stopped, LocalAiOwnership.None,
                    new Uri("http://127.0.0.1:18080"), "fixture", installed.Model.Id,
                    new(LocalAiModelAvailabilityState.Verified, now, new string('a', 64), 1),
                    null, null, null, now) { GatewayRouteRequiresResolution = false },
            };
            using var viewModel = new LocalAiPageViewModel(runtime, new InertGateway(), new InertCommands(),
                new WinUIDispatcher(ui.Dispatcher), new FixedHardwareProbe(hardware), new InertSwitcher(installed));
            var page = new LocalAiPage { DataContext = viewModel };
            ui.Container.Children.Add(page);
            try
            {
                viewModel.Activate(null);
                await OnboardingNativeProof.ApplyThemeSurfaceAsync(ui.Container, theme);
                var selector = Assert.IsType<ComboBox>(page.FindName("LocalAiModelSelector"));
                await TestSupport.WaitForRenderedConditionAsync(
                    () => page.IsLoaded && viewModel.IsAvailabilityKnown && viewModel.ModelOptions.Count > 0 &&
                        selector.SelectedItem is ComboBoxItem,
                    "16 GiB Local AI model list with Bonsai installed");

                // Bonsai stays listed and selected as the current model; Inkling is the recommendation.
                Assert.Equal(
                    new[] { LocalModelCatalog.Bonsai2ModelId, LocalModelCatalog.Inkling2MiniIq3XxsModelId }.Order(),
                    viewModel.ModelOptions.Select(option => option.ModelId).Order());
                var bonsai = Assert.Single(viewModel.ModelOptions, option => option.ModelId == LocalModelCatalog.Bonsai2ModelId);
                Assert.True(bonsai.IsCurrent);
                Assert.True(Assert.Single(viewModel.ModelOptions,
                    option => option.ModelId == LocalModelCatalog.Inkling2MiniIq3XxsModelId).IsRecommended);
                var items = selector.Items.OfType<ComboBoxItem>().ToArray();
                var selected = Assert.IsType<ComboBoxItem>(selector.SelectedItem);
                Assert.Equal(LocalModelCatalog.Bonsai2ModelId, selected.Tag as string);
                Assert.EndsWith("(current)", Assert.IsType<string>(selected.Content));

                selector.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                page.UpdateLayout();
                await OnboardingNativeProof.NextCompositionAsync();
                OnboardingNativeProof.ActivateOwned(ui.TestWindow);
                using (await OnboardingNativeProof.CaptureAsync(ui.TestWindow,
                    $"inkling-tier-settings-Discrete16GiB-bonsai-kept-{theme}", output, ["Bonsai"],
                    new { surface = "settings", tier = "Discrete16GiB", theme = theme.ToString(),
                        syntheticHardware = true, installed = installed.Model.Id,
                        listed = items.Select(item => item.Content?.ToString()).ToArray() },
                    requiredContent: page)) { }
                OnboardingNativeProof.AssertSourceUnchanged();
            }
            finally
            {
                ui.Container.Children.Clear();
                ui.TestWindow.AppWindow.Resize(originalSize);
                ui.TestWindow.AppWindow.Move(originalPosition);
            }
        });
    }

    private static void FitWindow(Window window)
    {
        var workArea = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        window.AppWindow.Resize(new(Math.Min(1050, workArea.Width - 24), Math.Min(950, workArea.Height - 24)));
        window.AppWindow.Move(new(workArea.X + 12, workArea.Y + 12));
    }

    private sealed class FixedHardwareProbe(HostHardwareInfo hardware) : IHostHardwareProbe
    {
        public HostHardwareInfo Probe() => hardware;
    }

    private sealed class InertRuntime : ILocalAiRuntime
    {
        public bool RequiresNativeSelection { get; set; }
        public event EventHandler? SelectionChanged { add { } remove { } }
        public LocalAiRuntimeSnapshot Snapshot { get; init; } = LocalAiRuntimeSnapshot.Initial(
            new Uri("http://127.0.0.1:18080"), DateTimeOffset.UtcNow);
        public event EventHandler<LocalAiRuntimeSnapshotChangedEventArgs>? StateChanged { add { } remove { } }
        public Task<LocalAiRuntimeSnapshot> RefreshAsync(CancellationToken cancellationToken = default) => Task.FromResult(Snapshot);
        public Task<LocalAiRuntimeSnapshot> EnsureStartedAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LocalAiRuntimeSnapshot> ResumeAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LocalAiRuntimeSnapshot> StopAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<LocalAiRuntimeSnapshot> RestartAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InertSwitcher(LocalInferencePlan? installedPlan = null) : ILocalAiModelSwitcher
    {
        public Task<LocalInferencePlan?> LoadInstalledPlanAsync(CancellationToken ct) => Task.FromResult<LocalInferencePlan?>(installedPlan);
        public Task<LocalAiModelSwitchTarget> PrepareCatalogAsync(HostHardwareInfo hardware, string modelId, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<LocalAiModelSwitchTarget> PrepareCustomAsync(HostHardwareInfo hardware, string reference, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task<LocalAiRuntimeSnapshot> SwitchAsync(LocalAiModelSwitchTarget target, bool force,
            IProgress<LocalAiModelSwitchProgress>? progress, CancellationToken ct) => throw new NotSupportedException();
        public bool IsSwitching => false;
        public event EventHandler? IsSwitchingChanged { add { } remove { } }
    }

    private sealed class InertGateway : IPermissionsPageRuntimeSource
    {
        public event EventHandler<PermissionsRuntimeSourceChangedEventArgs>? Changed { add { } remove { } }
        public PermissionsRuntimeSourceSnapshot Current { get; } = new(GatewayConnectionSnapshot.Idle,
            null, "", false, 0, [], [], PermissionsGatewayAllowlistState.NoConfig, PermissionsVoiceSetupRequirement.None);
    }

    private sealed class InertCommands : IAppCommands
    {
        public Task<bool> TryNavigateAsync(string pageTag, string? chatSessionKey = null) => Task.FromResult(false);
        public Task<bool> TryOpenDashboardAsync(string? path = null, string? expectedProfileId = null) => Task.FromResult(false);
        public void OpenDashboard(string? path = null) => throw new NotSupportedException();
        public void Navigate(string pageTag) => throw new NotSupportedException();
        public void Reconnect() => throw new NotSupportedException();
        public void Disconnect() => throw new NotSupportedException();
        public void ShowVoiceOverlay() => throw new NotSupportedException();
        public void ShowChat() => throw new NotSupportedException();
        public void CheckForUpdates() => throw new NotSupportedException();
        public void ShowOnboarding() => throw new NotSupportedException();
        public void ShowLocalAiSetup() => throw new NotSupportedException();
        public void ShowGatewayWizard() => throw new NotSupportedException();
        public void ShowConnectionStatus() => throw new NotSupportedException();
        public void NotifySettingsSaved() => throw new NotSupportedException();
        public Task<bool> ApplyAutoStart(SettingsWriteOrigin origin, bool autoStart) => throw new NotSupportedException();
        public Task<bool> ResendOpenTelemetryProbeAsync() => throw new NotSupportedException();
    }
}
