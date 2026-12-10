namespace BusLens.Bus;

/// <summary>
/// BusLens is a local development tool. It refuses any connection string that does not
/// point at the Service Bus emulator, so it can never be aimed at a real namespace by accident.
/// </summary>
public static class EmulatorGuard
{
    public static void EnsureEmulator(string? connectionString, string name)
    {
        if (!IsEmulator(connectionString))
            throw new InvalidOperationException(
                $"BusLens only connects to the local Service Bus emulator. Connection string '{name}' must contain UseDevelopmentEmulator=true.");
    }

    private static bool IsEmulator(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return false;

        foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) continue;
            var key = part[..eq].Trim();
            var value = part[(eq + 1)..].Trim();
            if (key.Equals("UseDevelopmentEmulator", StringComparison.OrdinalIgnoreCase))
                return value.Equals("true", StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }
}
