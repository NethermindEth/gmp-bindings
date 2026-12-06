// SPDX-FileCopyrightText: 2025 Demerzel Solutions Limited
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace Nethermind.GmpBindings.Tests;

public class LibraryVariantTests
{
    [Test]
    [Arguments(null, false, false)]
    [Arguments(null, true, true)]
    [Arguments("", true, true)]
    [Arguments("auto", false, false)]
    [Arguments("baseline", true, false)]
    [Arguments("BASELINE", true, false)]
    [Arguments("adx", false, false)]
    [Arguments("Adx", true, true)]
    public async Task Should_select_variant(string? variant, bool adxSupported, bool expected) =>
        await Assert.That(Gmp.UseAdx(variant, adxSupported)).IsEqualTo(expected);

    [Test]
    public async Task Should_load_selected_variant()
    {
        var expected = Gmp.UseAdx(Environment.GetEnvironmentVariable(Gmp.VariantVariable), Gmp.IsAdxSupported())
            && File.Exists(GetLibraryPath(Gmp.AdxLibraryName));

        await Assert.That(Gmp.version).IsNotEmpty();
        await Assert.That(Gmp.IsAdxLoaded).IsEqualTo(expected);
    }

    [Test]
    public async Task Should_match_across_variants()
    {
        var adxPath = GetLibraryPath(Gmp.AdxLibraryName);

        Skip.Unless(File.Exists(adxPath), $"{adxPath} is not found");
        Skip.Unless(Gmp.IsAdxSupported(), "The CPU does not support the ADX library");

        using var baseline = new GmpLibrary(GetLibraryPath("gmp"));
        using var adx = new GmpLibrary(adxPath);

        await Assert.That(adx.Handle).IsNotEqualTo(baseline.Handle);

        foreach (var (b, e, m) in GetCases())
        {
            var expected = baseline.PowmAndInvert(b, e, m);
            var actual = adx.PowmAndInvert(b, e, m);

            await Assert.That(actual).IsEqualTo(expected)
                .Because($"base {Convert.ToHexString(b)}, exponent {Convert.ToHexString(e)}, modulus {Convert.ToHexString(m)}");
        }
    }

    private static IEnumerable<(byte[] Base, byte[] Exponent, byte[] Modulus)> GetCases()
    {
        var random = new Random(1);

        byte[] Next(int length)
        {
            var bytes = new byte[length];
            random.NextBytes(bytes);
            return bytes;
        }

        yield return ([], [], [1]);
        yield return ([], [1], [7]);
        yield return ([5], [], [7]);
        yield return ([2], [1, 0], [3, 0xe5]);

        foreach (var length in (int[])[1, 8, 31, 32, 33, 64, 65, 100, 128, 129, 200, 256, 384, 512])
        {
            foreach (var odd in (bool[])[true, false])
            {
                var modulus = Next(length);
                modulus[0] |= 0x80;
                modulus[^1] = (byte)(odd ? modulus[^1] | 1 : modulus[^1] & 0xfe);

                yield return (Next(length), Next(length), modulus);
                yield return (Next(length + 7), Next(3), modulus);
            }
        }
    }

    private static string GetLibraryPath(string name)
    {
        string platform;

        if (OperatingSystem.IsLinux())
        {
            name = $"lib{name}.so";
            platform = "linux";
        }
        else if (OperatingSystem.IsMacOS())
        {
            name = $"lib{name}.dylib";
            platform = "osx";
        }
        else
        {
            name = $"{name}.dll";
            platform = "win";
        }

        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

        return Path.Combine(AppContext.BaseDirectory, "runtimes", $"{platform}-{arch}", "native", name);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Mpz
    {
        public int Alloc;
        public int Size;
        public nint Limbs;
    }

    /// <summary>
    /// Calls a GMP library file directly, so that two variants can run in one process.
    /// </summary>
    private sealed class GmpLibrary : IDisposable
    {
        private readonly unsafe delegate* unmanaged[Cdecl]<Mpz*, void> _init;
        private readonly unsafe delegate* unmanaged[Cdecl]<Mpz*, void> _clear;
        private readonly unsafe delegate* unmanaged[Cdecl]<Mpz*, nuint, int, nuint, int, nuint, byte*, void> _import;
        private readonly unsafe delegate* unmanaged[Cdecl]<byte*, nuint*, int, nuint, int, nuint, Mpz*, byte*> _export;
        private readonly unsafe delegate* unmanaged[Cdecl]<Mpz*, Mpz*, Mpz*, Mpz*, void> _powm;
        private readonly unsafe delegate* unmanaged[Cdecl]<Mpz*, Mpz*, Mpz*, int> _invert;

        // SAFETY: The function pointer types match the GMP 6.3 prototypes in gmp.h.
        public unsafe GmpLibrary(string path)
        {
            Handle = NativeLibrary.Load(path);

            _init = (delegate* unmanaged[Cdecl]<Mpz*, void>)NativeLibrary.GetExport(Handle, "__gmpz_init");
            _clear = (delegate* unmanaged[Cdecl]<Mpz*, void>)NativeLibrary.GetExport(Handle, "__gmpz_clear");
            _import = (delegate* unmanaged[Cdecl]<Mpz*, nuint, int, nuint, int, nuint, byte*, void>)NativeLibrary.GetExport(Handle, "__gmpz_import");
            _export = (delegate* unmanaged[Cdecl]<byte*, nuint*, int, nuint, int, nuint, Mpz*, byte*>)NativeLibrary.GetExport(Handle, "__gmpz_export");
            _powm = (delegate* unmanaged[Cdecl]<Mpz*, Mpz*, Mpz*, Mpz*, void>)NativeLibrary.GetExport(Handle, "__gmpz_powm");
            _invert = (delegate* unmanaged[Cdecl]<Mpz*, Mpz*, Mpz*, int>)NativeLibrary.GetExport(Handle, "__gmpz_invert");
        }

        public nint Handle { get; }

        /// <summary>
        /// Returns <c>base^exponent mod modulus</c> and <c>base^-1 mod modulus</c> as hex, or <c>none</c> if no inverse exists.
        /// </summary>
        public unsafe string PowmAndInvert(byte[] @base, byte[] exponent, byte[] modulus)
        {
            Mpz b, e, m, r;
            _init(&b);
            _init(&e);
            _init(&m);
            _init(&r);

            try
            {
                Import(&b, @base);
                Import(&e, exponent);
                Import(&m, modulus);

                _powm(&r, &b, &e, &m);
                var powm = Export(&r);

                var inverse = _invert(&r, &b, &m) != 0 ? Export(&r) : "none";

                return $"{powm} {inverse}";
            }
            finally
            {
                _clear(&b);
                _clear(&e);
                _clear(&m);
                _clear(&r);
            }
        }

        public void Dispose() => NativeLibrary.Free(Handle);

        private unsafe void Import(Mpz* x, byte[] value)
        {
            fixed (byte* ptr = value)
                _import(x, (nuint)value.Length, 1, 1, 1, 0, ptr);
        }

        private unsafe string Export(Mpz* x)
        {
            var buffer = new byte[Math.Abs(x->Size) * sizeof(nuint)];
            nuint count;

            fixed (byte* ptr = buffer)
                _export(ptr, &count, 1, 1, 1, 0, x);

            return Convert.ToHexString(buffer, 0, (int)count);
        }
    }
}
