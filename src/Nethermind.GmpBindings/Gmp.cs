// SPDX-FileCopyrightText: 2025 Demerzel Solutions Limited
// SPDX-License-Identifier: MIT

using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Runtime.Loader;

namespace Nethermind.GmpBindings;

public static partial class Gmp
{
    private const string LibraryName = "gmp";
    internal const string AdxLibraryName = "gmp-adx";
    internal const string VariantVariable = "NETHERMIND_GMP_VARIANT";

    private static readonly nint _library;

    static Gmp()
    {
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += OnResolvingUnmanagedDll;

        var assembly = typeof(Gmp).Assembly;

        if (UseAdx(Environment.GetEnvironmentVariable(VariantVariable), IsAdxSupported())
            && NativeLibrary.TryLoad(AdxLibraryName, assembly, default, out _library))
        {
            IsAdxLoaded = true;
        }
        else
        {
            _library = NativeLibrary.Load(LibraryName, assembly, default);
        }

        // All imports use the library selected above.
        NativeLibrary.SetDllImportResolver(assembly, static (name, _, _) =>
            LibraryName.Equals(name, StringComparison.Ordinal) ? _library : nint.Zero);

        version = Marshal.PtrToStringUTF8(
            Marshal.ReadIntPtr(NativeLibrary.GetExport(_library, "__gmp_version"))
            ) ?? string.Empty;

        // SAFETY: GMP owns the returned function pointers for the process lifetime.
        unsafe
        {
            mp_get_memory_functions(out _alloc, out _realloc, out _free);
        }
    }

    /// <summary>
    /// Gets whether the library built for CPUs with the BMI2 and ADX instructions is loaded.
    /// </summary>
    internal static bool IsAdxLoaded { get; }

    /// <summary>
    /// Selects the library variant.
    /// </summary>
    /// <param name="variant">The <see cref="VariantVariable"/> value: <c>baseline</c>, <c>adx</c>, or empty for auto.</param>
    /// <param name="adxSupported">Whether the CPU supports the ADX library.</param>
    /// <returns><c>true</c> to load the ADX library first.</returns>
    /// <remarks>
    /// <c>adx</c> does not bypass the CPU check: on a CPU without these instructions, the ADX library terminates the process.
    /// </remarks>
    internal static bool UseAdx(string? variant, bool adxSupported) =>
        adxSupported && !"baseline".Equals(variant, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Gets whether the CPU has all the instructions that the ADX library uses.
    /// </summary>
    /// <remarks>
    /// The ADX library uses the GMP kernels for Skylake. They use the BMI1, BMI2, ADX, LZCNT and
    /// POPCNT instructions. Its C code is compiled for x86-64-v3, which adds AVX2, FMA and MOVBE.
    /// <see cref="Avx2.IsSupported"/> also confirms that the OS enables the AVX state.
    /// .NET has no flags for MOVBE and ADX, so CPUID leaf 1 ECX bit 22 and leaf 7 EBX bit 19 are read.
    /// </remarks>
    internal static bool IsAdxSupported() =>
        Avx2.IsSupported
        && Fma.IsSupported
        && Bmi1.X64.IsSupported
        && Bmi2.X64.IsSupported
        && Lzcnt.X64.IsSupported
        && Popcnt.X64.IsSupported
        && (X86Base.CpuId(1, 0).Ecx & (1 << 22)) != 0
        && (X86Base.CpuId(7, 0).Ebx & (1 << 19)) != 0;

    private static nint OnResolvingUnmanagedDll(Assembly context, string name)
    {
        if (context != typeof(Gmp).Assembly
            || !(LibraryName.Equals(name, StringComparison.Ordinal) || AdxLibraryName.Equals(name, StringComparison.Ordinal)))
            return nint.Zero;

        string platform;

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            name = $"lib{name}.so";
            platform = "linux";
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
        {
            name = $"lib{name}.dylib";
            platform = "osx";
        }
        else if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
        {
            name = $"{name}.dll";
            platform = "win";
        }
        else
        {
            throw new PlatformNotSupportedException();
        }

        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

        return NativeLibrary.TryLoad($"runtimes/{platform}-{arch}/native/{name}", context, DllImportSearchPath.AssemblyDirectory, out var handle)
            ? handle
            : nint.Zero;
    }
}
