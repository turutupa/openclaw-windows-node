using System.Text;
using OpenClaw.Shared.Inference;
using OpenClaw.Shared.Inference.Catalog;
using Xunit;

namespace OpenClaw.Shared.Tests.Local;

// Probe only (side branch, never the PR): prints the fresh pick for discrete GPUs short of disk.
// It fails on purpose so the runner log carries the table.
public class Probe24GbLowDisk
{
    private const long GiB = 1024L * 1024 * 1024;

    [Fact]
    public void PrintFreshPicksOnLowDisk()
    {
        var sb = new StringBuilder("PROBE ");
        foreach (int gpu in new[] { 16, 20, 24, 32 })
        foreach (var (rt, cache, shared) in new (long, long, bool)[]
                 { (100, 100, true), (40, 40, true), (30, 30, true), (25, 25, true), (20, 20, true), (12, 12, false), (19, 100, false) })
        {
            HostHardwareInfo hw = new HostHardwareInfo(System.Runtime.InteropServices.Architecture.X64, 64 * GiB, 48 * GiB, new[] { new GpuInfo(GpuVendor.Nvidia, "NVIDIA RTX probe", gpu * GiB, gpu * GiB, DriverVersion: "616.30", CudaMajorVersion: 13, StableId: "GPU-probe") }, false, new(500 * GiB, 500 * GiB, true)) with
                { LocalAiDiskSpace = new(rt * GiB, cache * GiB, shared) };
            LocalInferenceEligibilityResult r = LocalInferenceEligibility.Evaluate(hw);
            sb.Append($"| gpu={gpu} rt={rt} cache={cache} shared={shared} -> {r.Status} {r.Plan?.Model.Id ?? r.FailureCode.ToString()} ");
        }
        Assert.Fail(sb.ToString());
    }
}
