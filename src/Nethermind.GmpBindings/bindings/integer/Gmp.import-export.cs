// SPDX-FileCopyrightText: 2025 Demerzel Solutions Limited
// SPDX-License-Identifier: MIT

#pragma warning disable IDE1006 // Naming Styles

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Nethermind.GmpBindings;

/// <summary>
/// Represents the functions of the GMP library.
/// </summary>
public static partial class Gmp
{
    private static class LimbFormat
    {
        internal static readonly int Bits = Marshal.ReadInt32(NativeLibrary.GetExport(_library, "__gmp_bits_per_limb"));
    }

    [LibraryImport(LibraryName, EntryPoint = "__gmpz_limbs_write")]
    private static unsafe partial ulong* LimbsWrite(in mpz_t number, nint count);

    [LibraryImport(LibraryName, EntryPoint = "__gmpz_limbs_finish")]
    private static partial void LimbsFinish(in mpz_t number, nint count);

    [LibraryImport(LibraryName, EntryPoint = "__gmpz_limbs_read")]
    private static unsafe partial ulong* LimbsRead(in mpz_t number);

    /// <summary>Assigns the unsigned big-endian magnitude to an initialized GMP integer.</summary>
    public static unsafe void SetUnsignedBigEndian(in mpz_t number, ReadOnlySpan<byte> bytes)
    {
        if (LimbFormat.Bits != 64 || bytes.IsEmpty)
        {
            fixed (byte* data = bytes)
                mpz_import(number, (nuint)bytes.Length, 1, 1, 1, 0, data);
            return;
        }

        int full = bytes.Length / sizeof(ulong);
        int remaining = bytes.Length % sizeof(ulong);
        int count = full + (remaining == 0 ? 0 : 1);
        ulong* limbs = LimbsWrite(number, count);
        for (int i = 0; i < full; i++)
            limbs[i] = BinaryPrimitives.ReadUInt64BigEndian(bytes.Slice(bytes.Length - (i + 1) * sizeof(ulong)));
        if (remaining != 0)
        {
            ulong high = 0;
            foreach (byte value in bytes[..remaining])
                high = (high << 8) | value;
            limbs[full] = high;
        }
        LimbsFinish(number, count);
    }

    /// <summary>Writes the magnitude in big-endian order, padding to the destination width. Returns false if it does not fit.</summary>
    public static unsafe bool TryWriteMagnitudeBigEndian(in mpz_t number, Span<byte> destination)
    {
        if (number._mp_size == 0)
        {
            destination.Clear();
            return true;
        }

        if (LimbFormat.Bits != 64)
        {
            nuint length = (mpz_sizeinbase(number, 2) + 7) / 8;
            if (length > (nuint)destination.Length) return false;
            int offset = destination.Length - (int)length;
            destination[..offset].Clear();
            fixed (byte* data = destination[offset..])
                mpz_export(data, out _, 1, 1, 1, 0, number);
            return true;
        }

        int count = Math.Abs(number._mp_size);
        ulong* limbs = LimbsRead(number);
        ulong high = limbs[count - 1];
        int highBytes = sizeof(ulong) - BitOperations.LeadingZeroCount(high) / 8;
        if ((long)(count - 1) * sizeof(ulong) + highBytes > destination.Length)
            return false;

        int end = destination.Length;
        for (int i = 0; i < count - 1; i++)
        {
            end -= sizeof(ulong);
            BinaryPrimitives.WriteUInt64BigEndian(destination[end..], limbs[i]);
        }
        for (int i = 0; i < highBytes; i++)
        {
            destination[--end] = (byte)high;
            high >>= 8;
        }
        destination[..end].Clear();
        return true;
    }

    /// <summary>
    /// <see href="https://gmplib.org/manual/Integer-Import-and-Export#index-mpz_005fimport">See the GMP manual</see>
    /// </summary>
    [LibraryImport(LibraryName, EntryPoint = "__gmpz_import")]
    public static unsafe partial void mpz_import(in mpz_t rop, nuint count, int order, nuint size, int endian, nuint nails, void* op);

    /// <summary>
    /// <see href="https://gmplib.org/manual/Integer-Import-and-Export#index-mpz_005fexport">See the GMP manual</see>
    /// </summary>
    [LibraryImport(LibraryName, EntryPoint = "__gmpz_export")]
    public static unsafe partial void* mpz_export(void* rop, out nuint countp, int order, nuint size, int endian, nuint nails, in mpz_t op);
}
