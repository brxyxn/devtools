namespace DevTools.Data.Tests;

public class DataPathsTests
{
    // A fake environment: a dictionary lookup instead of the real process environment.
    private static Func<string, string?> Env(params (string Key, string Value)[] vars) =>
        key => vars.FirstOrDefault(v => v.Key == key).Value;

    [Fact]
    public void Environment_variable_wins()
    {
        var dir = Path.Combine(Path.GetTempPath(), "devtools-custom");

        var resolved = DataPaths.ResolveDataDirectory(Env((DataPaths.DataDirVariable, dir)), runningInContainer: true);

        Assert.Equal(Path.GetFullPath(dir), resolved);
    }

    [Fact]
    public void Container_uses_slash_data()
    {
        Assert.Equal("/data", DataPaths.ResolveDataDirectory(Env(("DOTNET_RUNNING_IN_CONTAINER", "true"))));
    }

    [Fact]
    public void Desktop_uses_per_user_app_data_folder()
    {
        var resolved = DataPaths.ResolveDataDirectory(Env(), runningInContainer: false);

        Assert.EndsWith(Path.Combine("", "DevTools"), resolved);
        Assert.True(Path.IsPathRooted(resolved));
        Assert.DoesNotContain(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar), resolved);
    }
}
