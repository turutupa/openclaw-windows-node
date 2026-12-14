// PR #2531 proof host. Loads OpenClaw.SetupEngine.dll (and its dependencies) from a published build folder
// and runs OpenClaw.SetupEngine.Program.Main, the engine's documented headless CLI, with the given arguments.
// Usage: EngineHost.exe <build folder> <engine args...>
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;

string dir = Path.GetFullPath(args[0]);
AssemblyLoadContext.Default.Resolving += (context, name) =>
{
    string candidate = Path.Combine(dir, name.Name + ".dll");
    return File.Exists(candidate) ? context.LoadFromAssemblyPath(candidate) : null;
};
string enginePath = Path.Combine(dir, "OpenClaw.SetupEngine.dll");
Assembly engine = AssemblyLoadContext.Default.LoadFromAssemblyPath(enginePath);
Console.WriteLine($"[host] engine {FileVersionInfo.GetVersionInfo(enginePath).ProductVersion} from {dir}");
MethodInfo main = engine.GetType("OpenClaw.SetupEngine.Program", throwOnError: true)!.GetMethod("Main")!;
return await (Task<int>)main.Invoke(null, [args[1..]])!;
