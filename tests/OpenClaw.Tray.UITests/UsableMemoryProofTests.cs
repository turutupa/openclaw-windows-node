using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenClaw.SetupEngine;
using OpenClaw.SetupEngine.UI;
using OpenClaw.SetupEngine.UI.Controls;
using OpenClaw.Shared.Inference;
using OpenClaw.TestSupport;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit.Abstractions;

namespace OpenClaw.Tray.UITests;

// Proof branch only, not part of the PR: the real setup screen with CUDA memory readings from real cards.
[Collection(UICollection.Name)]
public sealed class UsableMemoryProofTests(UIThreadFixture ui, ITestOutputHelper output)
{
    private static readonly bool Baseline = false;

    [Theory]
    [InlineData("rtx4090-ecc", "NVIDIA GeForce RTX 4090", 23028, 21501, 64, true)]
    [InlineData("rtx4060-8gb", "NVIDIA GeForce RTX 4060", 8187, 7107, 16, true)]
    [InlineData("rtx3050-6gb", "NVIDIA GeForce RTX 3050", 6144, 5100, 32, false)]
    public async Task Setup_ShowsWhatFitsTheCard(string slug, string gpu, int totalMiB, int freeMiB, int ramGiB, bool fits)
    {
        OnboardingNativeProof.AssertIsolatedRoots();
        using var directory = new TempDirectory("usable-memory-proof-");
        var configPath = directory.Combine("setup.json");
        File.WriteAllText(configPath, JsonSerializer.Serialize(new SetupConfig()));
        await ui.RunOnUIAsync(async () =>
        {
            var resources = OnboardingWindowsFlowTests.LoadProgressResources(
                Environment.GetEnvironmentVariable("OPENCLAW_REPO_ROOT")!);
            Application.Current.Resources.MergedDictionaries.Add(resources);
            SetupWindow? window = null;
            try
            {
                window = OnboardingNativeProof.CreateWindow(() => new SetupWindow(configPath: configPath,
                    dataDir: directory.Combine("data"), localDataDir: directory.Combine("local"), commandLineArgs: []));
                window.AccessDraft.Config.NativeLocalAiAcquisition = true;
                var workArea = DisplayArea.GetFromWindowId(window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                window.AppWindow.Resize(new(Math.Min(1050, workArea.Width - 24), Math.Min(950, workArea.Height - 24)));
                window.AppWindow.Move(new(workArea.X + 12, workArea.Y + 12));
                var probeField = typeof(SetupWindow).GetField("_localAiHardwareProbe", BindingFlags.NonPublic | BindingFlags.Instance)!;
                probeField.SetValue(window, Activator.CreateInstance(probeField.FieldType,
                    new Func<HostHardwareInfo>(() => Hardware(gpu, totalMiB, freeMiB, ramGiB))));
                var root = Assert.IsType<Grid>(window.Content);
                var frame = Assert.IsType<Frame>(root.FindName("RootFrame"));
                using var navigation = OnboardingNativeProof.TrackNavigation(frame);
                window.NavigateToLocalAiSetup();
                OnboardingNativeProof.ActivateOwned(window);
                await OnboardingNativeProof.ApplyThemeSurfaceAsync(root, ElementTheme.Light);
                var page = Assert.IsAssignableFrom<Page>(frame.Content);
                var control = Assert.IsType<LocalAiSetupControl>(page.FindName("LocalAiOptions"));
                var toggle = Assert.IsType<ToggleSwitch>(control.FindName("LocalAiToggle"));
                var panel = Assert.IsType<InfoBar>(control.FindName("LocalAiUnavailablePanel"));
                var selector = Assert.IsType<ComboBox>(control.FindName("LocalAiModelSelector"));
                var progress = Assert.IsType<ProgressRing>(control.FindName("LocalAiAvailabilityProgressRing"));
                var details = Assert.IsType<HyperlinkButton>(control.FindName("LocalAiUnavailableDetailsButton"));
                var reason = Assert.IsType<TextBlock>(control.FindName("LocalAiUnavailableReasonText"));
                var status = Assert.IsType<TextBlock>(control.FindName("LocalAiHardwareStatusText"));
                await TestSupport.WaitForRenderedConditionAsync(
                    () => control.IsLoaded && !progress.IsActive &&
                        (panel.Visibility == Visibility.Visible || selector.SelectedItem is ComboBoxItem),
                    "hardware check finished");

                string[] labels;
                if (fits && !Baseline)
                {
                    toggle.IsOn = true;
                    await TestSupport.WaitForRenderedConditionAsync(
                        () => !string.IsNullOrWhiteSpace(status.Text), "hardware status text");
                    output.WriteLine($"{slug}: {(selector.SelectedItem as ComboBoxItem)?.Content} | {status.Text}");
                    Assert.Equal(Visibility.Collapsed, panel.Visibility);
                    Assert.Contains("usable on", status.Text);
                    labels = ["usable on"];
                }
                else
                {
                    Assert.Equal(Visibility.Visible, panel.Visibility);
                    if (details.Visibility == Visibility.Visible)
                    {
                        Assert.IsAssignableFrom<IInvokeProvider>(new HyperlinkButtonAutomationPeer(details)
                            .GetPattern(PatternInterface.Invoke)).Invoke();
                        await TestSupport.WaitForRenderedConditionAsync(
                            () => reason.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(reason.Text),
                            "See why explanation");
                    }
                    output.WriteLine($"{slug}: {panel.Title} | {panel.Message} | {reason.Text}");
                    if (!Baseline)
                        Assert.Contains("usable", reason.Text);
                    labels = [panel.Title];
                }

                using var capture = await OnboardingNativeProof.CaptureAsync(window,
                    $"{(Baseline ? "before" : "after")}-{slug}", output, labels,
                    new { baseline = Baseline, gpu, totalMiB, freeMiB, ramGiB, readingsFedToProbe = true },
                    requiredContent: page);
                OnboardingNativeProof.AssertSourceUnchanged();
            }
            finally
            {
                if (window is not null)
                {
                    window.Close();
                    await window.CleanupCompleted.WaitAsync(TimeSpan.FromSeconds(10));
                }
                Application.Current.Resources.MergedDictionaries.Remove(resources);
            }
        });
    }

    private static HostHardwareInfo Hardware(string gpu, int totalMiB, int freeMiB, int ramGiB)
    {
        // Windows reports slightly less than the installed memory.
        long ram = ((long)ramGiB << 30) - (200L << 20);
        var hardware = new HostHardwareInfo(Architecture.X64, ram, ram / 2,
            [new(GpuVendor.Nvidia, gpu, (long)totalMiB << 20, (long)freeMiB << 20, CudaMajorVersion: 13,
                StableId: "usable-memory-proof")], false);
        return hardware with { LocalAiDiskSpace = new(200L << 30, 200L << 30, true) };
    }
}
