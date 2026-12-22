using System.Runtime.InteropServices;

namespace BuildInformation;

public enum Cpu
{
    X86,
    X86_64,
    Aarch64,
    Unknown
}

public enum OperatingSystem
{
    MacOS,
    Linux,
    Windows,
    FreeBSD,
    Unknown,
}

public static class BuildInfoExtensions
{
    public static string ToDescription(this Cpu cpu) => cpu switch
    {
        Cpu.X86        => "x86",
        Cpu.X86_64     => "x86_64",
        Cpu.Aarch64    => "aarch64",
        _              => "unknown",
    };

    public static string ToDescription(this OperatingSystem os) => os switch
    {
        OperatingSystem.MacOS   => "macOS",
        OperatingSystem.Linux   => "Linux",
        OperatingSystem.Windows => "Windows",
        OperatingSystem.FreeBSD => "FreeBSD",
        _                       => "unknown",
    };
}

public class BuildIdentifiers
{
    public static Cpu Arch
    {
        get
        {
#if ARCH_ARM64
            return Cpu.Aarch64;
#elif ARCH_X64
            return Cpu.X86_64;
#elif ARCH_X86
            return Cpu.X86;
#else
            return Cpu.Unknown;
#endif
        }
    }
    public static OperatingSystem OperatingSystem
    {
        get
        {
#if __APPLE__
            return OperatingSystem.MacOS;
#elif __linux__
            return OperatingSystem.Linux;
#elif _WIN32
            return OperatingSystem.Windows;
#elif __FreeBSD__
            return OperatingSystem.FreeBSD;
#else
            return OperatingSystem.Unknown;
#endif
        }
    }
    public static string Description
    {
        get
        {
            return RuntimeInformation.OSDescription;
        }
    }
}
