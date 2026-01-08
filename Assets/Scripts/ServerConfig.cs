using System;

public static class ServerConfig
{
    private const int DefaultPort = 7777;

    private static int? _port;
    public static int Port => _port ??= GetPortFromArgsOrDefault();

    private static int GetPortFromArgsOrDefault()
    {
        var args = Environment.GetCommandLineArgs();

        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "-port", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(args[i + 1], out var parsedPort))
                {
                    return parsedPort;
                }
            }
        }

        // Fallback if -port is not provided or invalid
        return DefaultPort;
    }
}
