using Veuz.Server.Hosting;

var parsed = CliArgs.Parse(args);
if (parsed.ShowHelp)
{
    Console.WriteLine(CliArgs.Usage);
    return 0;
}

if (parsed.Error is not null)
{
    Console.Error.WriteLine(parsed.Error);
    Console.Error.WriteLine();
    Console.Error.WriteLine(CliArgs.Usage);
    return 2;
}

var builder = WebApplication.CreateBuilder(parsed.RemainingArgs);
builder.Configuration.AddInMemoryCollection(parsed.Settings);
builder.AddVeuzServer();

var app = builder.Build();
app.UseVeuzServer();

await app.RunAsync();
return 0;

public partial class Program;
