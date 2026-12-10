namespace BusLens.Tests.Unit;

public class EmulatorGuardTests
{
    private const string Emulator =
        "Endpoint=sb://localhost:5672;SharedAccessKeyName=RootManageSharedAccessKey;SharedAccessKey=SAS_KEY_VALUE;UseDevelopmentEmulator=true;";

    [Fact]
    public void Accepts_EmulatorConnectionString() =>
        EmulatorGuard.EnsureEmulator(Emulator, "messaging");

    [Fact]
    public void Accepts_CaseInsensitive() =>
        EmulatorGuard.EnsureEmulator("Endpoint=sb://localhost;usedevelopmentemulator=TRUE", "messaging");

    [Fact]
    public void Refuses_RealNamespace()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => EmulatorGuard.EnsureEmulator(
            "Endpoint=sb://x.servicebus.windows.net/;SharedAccessKeyName=a;SharedAccessKey=b", "messaging"));
        Assert.Contains("UseDevelopmentEmulator=true", ex.Message);
        Assert.Contains("'messaging'", ex.Message);
    }

    [Fact]
    public void Refuses_Null() =>
        Assert.Throws<InvalidOperationException>(() => EmulatorGuard.EnsureEmulator(null, "management"));

    [Fact]
    public void Refuses_FalseFlag() =>
        Assert.Throws<InvalidOperationException>(() =>
            EmulatorGuard.EnsureEmulator("Endpoint=sb://localhost;UseDevelopmentEmulator=false", "messaging"));

    [Fact]
    public void Refuses_FlagHiddenInsideAnotherValue() =>
        Assert.Throws<InvalidOperationException>(() =>
            EmulatorGuard.EnsureEmulator("Endpoint=sb://x.servicebus.windows.net/;SharedAccessKey=UseDevelopmentEmulator=true", "messaging"));

    // The startup check: what someone running the image or the project sees when the configuration is wrong.

    [Fact]
    public void StartupCheck_Passes_WithTwoEmulatorConnectionStrings() =>
        Assert.Null(BusLens.StartupCheck.Problem(Emulator, Emulator.Replace("5672", "5300")));

    [Fact]
    public void StartupCheck_Missing_NamesBothVariables_AndShowsAnExample()
    {
        var problem = BusLens.StartupCheck.Problem(null, "  ");

        Assert.NotNull(problem);
        Assert.Contains("ConnectionStrings__messaging is not set", problem);
        Assert.Contains("ConnectionStrings__management is not set", problem);
        Assert.Contains("UseDevelopmentEmulator=true", problem);
        Assert.Contains("docker run", problem);
        Assert.Contains("-p 127.0.0.1:5180:8080", problem);
        Assert.Contains("host.containers.internal", problem); // Podman
        Assert.Contains("AddBusLens", problem);
    }

    [Fact]
    public void StartupCheck_RealNamespace_SaysWhy_WithoutEchoingTheSecret()
    {
        const string real = "Endpoint=sb://x.servicebus.windows.net/;SharedAccessKeyName=a;SharedAccessKey=TOP-SECRET";

        var problem = BusLens.StartupCheck.Problem(real, Emulator);

        Assert.NotNull(problem);
        Assert.Contains("ConnectionStrings__messaging is not an emulator connection string", problem);
        Assert.DoesNotContain("management is", problem);
        Assert.DoesNotContain("TOP-SECRET", problem);
    }
}
