namespace Kable.SoakRunner;

using System;
using System.Globalization;

internal enum SoakMode
{
    Gem300Loopback,
    Gem300Equipment,
    Gem300Host,
    ModbusTcp
}

internal sealed record SoakOptions(
    SoakMode Mode,
    TimeSpan Duration,
    string Host,
    int Port,
    string? ModelPath,
    string? SpoolDbPath,
    double ReportIntervalSeconds)
{
    public static bool TryParse(string[] args, out SoakOptions? options, out string? error, out bool showHelp)
    {
        options = null;
        error = null;
        showHelp = false;

        SoakMode? mode = null;
        TimeSpan duration = TimeSpan.FromSeconds(10);
        string host = "127.0.0.1";
        int? port = null;
        string? modelPath = null;
        string? spoolDbPath = null;
        double reportIntervalSeconds = 5.0;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (string.Equals(arg, "--help", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-h", StringComparison.OrdinalIgnoreCase))
            {
                showHelp = true;
                return false;
            }

            if (!TryReadValue(args, ref i, out string value, out error))
            {
                return false;
            }

            if (string.Equals(arg, "--mode", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseMode(value, out SoakMode parsedMode))
                {
                    error = $"Unsupported --mode '{value}'. Expected gem300-loopback|gem300-equipment|gem300-host|modbus-tcp.";
                    return false;
                }

                mode = parsedMode;
            }
            else if (string.Equals(arg, "--duration", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseDuration(value, out duration) || duration <= TimeSpan.Zero)
                {
                    error = $"Invalid --duration '{value}'. Expected positive TimeSpan (e.g. 00:00:05 or 24:00:00).";
                    return false;
                }
            }
            else if (string.Equals(arg, "--host", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    error = "--host cannot be empty.";
                    return false;
                }

                host = value;
            }
            else if (string.Equals(arg, "--port", StringComparison.OrdinalIgnoreCase))
            {
                if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedPort) ||
                    parsedPort < 0 ||
                    parsedPort > 65535)
                {
                    error = $"Invalid --port '{value}'. Expected integer 0..65535.";
                    return false;
                }

                port = parsedPort;
            }
            else if (string.Equals(arg, "--model", StringComparison.OrdinalIgnoreCase))
            {
                modelPath = value;
            }
            else if (string.Equals(arg, "--spool-db", StringComparison.OrdinalIgnoreCase))
            {
                spoolDbPath = value;
            }
            else if (string.Equals(arg, "--report-interval", StringComparison.OrdinalIgnoreCase))
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out reportIntervalSeconds) ||
                    reportIntervalSeconds <= 0)
                {
                    error = $"Invalid --report-interval '{value}'. Expected positive seconds.";
                    return false;
                }
            }
            else
            {
                error = $"Unknown option '{arg}'.";
                return false;
            }
        }

        if (!mode.HasValue)
        {
            error = "Missing required --mode option.";
            return false;
        }

        int resolvedPort = port ?? mode.Value switch
        {
            SoakMode.Gem300Equipment => 5000,
            SoakMode.Gem300Host => 5000,
            _ => 0
        };

        options = new SoakOptions(
            mode.Value,
            duration,
            host,
            resolvedPort,
            modelPath,
            spoolDbPath,
            reportIntervalSeconds);
        return true;
    }

    public static string GetUsage() => """
        Usage: Kable.SoakRunner --mode <mode> [options]
          --mode <gem300-loopback|gem300-equipment|gem300-host|modbus-tcp>
          --duration <TimeSpan>        e.g. 00:00:05 or 24:00:00 (default: 00:00:10)
          --host <ip>                  default: 127.0.0.1
          --port <port>                0=ephemeral loopback (default: 0 for loopback/modbus, 5000 for gem300-equipment/host)
          --model <gem-model.yaml>     optional declarative GEM model YAML path
          --spool-db <local-path.db>   optional SQLite WAL spool database path
          --report-interval <seconds>  telemetry interval in seconds (default: 5)
        """;

    private static bool TryReadValue(string[] args, ref int index, out string value, out string? error)
    {
        if (index + 1 >= args.Length)
        {
            value = string.Empty;
            error = $"Missing value for option '{args[index]}'.";
            return false;
        }

        index++;
        value = args[index];
        error = null;
        return true;
    }

    private static bool TryParseMode(string value, out SoakMode mode)
    {
        if (string.Equals(value, "gem300-loopback", StringComparison.OrdinalIgnoreCase))
        {
            mode = SoakMode.Gem300Loopback;
            return true;
        }

        if (string.Equals(value, "gem300-equipment", StringComparison.OrdinalIgnoreCase))
        {
            mode = SoakMode.Gem300Equipment;
            return true;
        }

        if (string.Equals(value, "gem300-host", StringComparison.OrdinalIgnoreCase))
        {
            mode = SoakMode.Gem300Host;
            return true;
        }

        if (string.Equals(value, "modbus-tcp", StringComparison.OrdinalIgnoreCase))
        {
            mode = SoakMode.ModbusTcp;
            return true;
        }

        mode = default;
        return false;
    }

    private static bool TryParseDuration(string raw, out TimeSpan duration)
    {
        if (TimeSpan.TryParse(raw, CultureInfo.InvariantCulture, out duration))
        {
            return true;
        }

        string[] parts = raw.Split(':');
        if (parts.Length == 3 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int hours) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int minutes) &&
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) &&
            hours >= 0 &&
            minutes is >= 0 and < 60 &&
            seconds is >= 0 and < 60)
        {
            duration = TimeSpan.FromHours(hours) + TimeSpan.FromMinutes(minutes) + TimeSpan.FromSeconds(seconds);
            return true;
        }

        duration = TimeSpan.Zero;
        return false;
    }
}
