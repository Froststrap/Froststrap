// SPDX-FileCopyrightText: 2026 Froststrap
//
// SPDX-License-Identifier: MPL-2.0

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Logging;
using Froststrap.Backend;

namespace Froststrap.Startup;

internal sealed class AvaloniaLogSink(LogEventLevel minimumLevel) : ILogSink
{
    // Avalonia has no public API for the active rendering backend, but it logs an error per backend it
    // couldn't start (e.g. "Unable to initialize GLX-based rendering" under area OpenGL)
    private static readonly string[] GraphicsAreas = ["OpenGL", "Vulkan", "Metal", "Direct3D", "Angle"];
    private static readonly ConcurrentDictionary<string, byte> _failedGraphicsBackends = new(StringComparer.Ordinal);

    /// <summary>Graphics backends Avalonia logged an error for, i.e. ones it couldn't start (shown by the F3 overlay).</summary>
    public static IReadOnlyCollection<string> FailedGraphicsBackends => _failedGraphicsBackends.Keys.Order(StringComparer.Ordinal).ToArray();

    public bool IsEnabled(LogEventLevel level, string area)
        => level >= minimumLevel;

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        => Log(level, area, source, messageTemplate, []);

    public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
    {
        if (level >= LogEventLevel.Error && GraphicsAreas.Contains(area, StringComparer.Ordinal))
            _failedGraphicsBackends.TryAdd(area, 0);

        if (!IsEnabled(level, area))
            return;

        string message = FormatTemplate(messageTemplate, propertyValues);

        if (DescribeSource(source) is { } sender)
            message = $"{sender}: {message}";

        HostLog.Write(ToHostLevel(level), $"Avalonia.{area}", message);
    }

    private static HostLogLevel ToHostLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => HostLogLevel.Trace,
        LogEventLevel.Debug => HostLogLevel.Debug,
        LogEventLevel.Information => HostLogLevel.Info,
        LogEventLevel.Warning => HostLogLevel.Warn,
        _ => HostLogLevel.Error,
    };

    private static string? DescribeSource(object? source)
    {
        if (source is null)
            return null;

        string description = source.GetType().Name;

        if (source is StyledElement { Name: { Length: > 0 } name })
            description += $"#{name}";

        return $"{description} ({RuntimeHelpers.GetHashCode(source):x8})";
    }

    private static string FormatTemplate(string template, object?[] values)
    {
        if (values.Length == 0 || !template.Contains('{', StringComparison.Ordinal))
            return template;

        var builder = new StringBuilder(template.Length + 32);
        int next = 0;

        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];

            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{')
            {
                builder.Append('{');
                i++;
                continue;
            }

            if (c == '}' && i + 1 < template.Length && template[i + 1] == '}')
            {
                builder.Append('}');
                i++;
                continue;
            }

            int close = c == '{' ? template.IndexOf('}', i + 1, StringComparison.Ordinal) : -1;
            if (close < 0 || next >= values.Length)
            {
                builder.Append(c);
                continue;
            }

            builder.Append(FormatValue(values[next++]));
            i = close;
        }

        return builder.ToString();
    }

    private static string FormatValue(object? value) => value switch
    {
        null => "(null)",
        string text => text,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? value.GetType().Name,
    };
}

internal static class AvaloniaLogSinkExtensions
{
    public const string LevelOverrideVariable = "FROSTSTRAP_AVALONIA_LOG";

    public static AppBuilder LogToHost(this AppBuilder builder, LogEventLevel minimumLevel = LogEventLevel.Warning)
    {
        if (Enum.TryParse(Environment.GetEnvironmentVariable(LevelOverrideVariable), ignoreCase: true, out LogEventLevel overridden))
            minimumLevel = overridden;

        Avalonia.Logging.Logger.Sink = new AvaloniaLogSink(minimumLevel);
        return builder;
    }
}
