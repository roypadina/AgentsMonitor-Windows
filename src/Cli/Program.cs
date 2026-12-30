using System.Reflection;
using System.Text;
using AgentsMonitor;

#if DEBUG
const bool debugBuild = true;
#else
const bool debugBuild = false;
#endif

Console.OutputEncoding = new UTF8Encoding(false);
var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()!
    .InformationalVersion.Split('+')[0];
return await new CommandProgram(new CommandEngine(version)).Run(args, Console.OpenStandardInput(), Console.Out, Console.Error,
    Environment.CurrentDirectory, Environment.GetEnvironmentVariable(CommandPlace.HomeVariable), debugBuild);
