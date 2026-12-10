// Web launcher: `dotnet run --project src/DevTools.Web`, or the Docker image.
// DEV NOTE: a Program.cs with statements at the top level and no class is C#'s "top-level statements" —
// the compiler wraps it in a Main method for you, so it reads like Go's func main().
using DevTools.Web;

var app = DevToolsHost.Build(new WebApplicationOptions { Args = args });
app.Run();

// DEV NOTE: exposes the compiler-generated Program class publicly so integration tests can start the app
// with WebApplicationFactory<Program>. `partial` lets us add to a class that the compiler also writes.
public partial class Program;
