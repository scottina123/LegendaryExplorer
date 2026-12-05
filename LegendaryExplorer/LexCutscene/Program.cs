using LexCutscene;
using LexCutscene.Util;

// lexcut <verb> [options]. Every verb prints JSON (or writes it with --out) so agents can drive it; "mcp" serves the
// same verbs over the Model Context Protocol on stdio.
try
{
    var argv = args.ToList();
    if (argv.Count == 0 || argv[0] is "-h" or "--help" or "help") { Console.WriteLine(Verbs.Usage); return 0; }
    var a = new Args(argv.Skip(1));
    Env.Configure(a);
    if (argv[0] == "mcp") return Mcp.Serve();
    var result = Verbs.Run(argv[0], a);
    if (result != null) Console.WriteLine(result);
    return 0;
}
catch (UsageException e)
{
    Console.Error.WriteLine("usage error: " + e.Message);
    Console.Error.WriteLine(Verbs.Usage);
    return 2;
}
catch (Exception e)
{
    Console.Error.WriteLine($"error: {e.GetType().Name}: {e.Message}");
    Console.Error.WriteLine(e.StackTrace);
    return 1;
}
