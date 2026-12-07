// SPDX-FileCopyrightText: 2025 Demerzel Solutions Limited
// SPDX-License-Identifier: MIT

using System.Runtime.InteropServices;

namespace Nethermind.GmpBindings.Tests;

public class ImportExportTests
{
    [Test]
    public async Task Word_conversion_matches_unsigned_big_endian_magnitudes()
    {
        var random = new Random(198);
        for (int length = 0; length <= 513; length++)
        {
            byte[] data = new byte[length];
            random.NextBytes(data);
            if (length % 3 == 0) data.AsSpan(0, length / 2).Clear();
            if (length % 17 == 0) Array.Clear(data);
            byte[] actual = ConvertMagnitude(data, length + 3);
            byte[] expected = new byte[length + 3];
            data.CopyTo(expected, 3);
            await Assert.That(actual.AsSpan().SequenceEqual(expected)).IsTrue();
        }
    }

    private static unsafe byte[] ConvertMagnitude(ReadOnlySpan<byte> data, int width)
    {
        using var value = mpz_t.Create((nuint)1);
        using var reference = mpz_t.Create();
        Gmp.SetUnsignedBigEndian(value, data);
        fixed (byte* bytes = data)
            Gmp.mpz_import(reference, (nuint)data.Length, 1, 1, 1, 0, bytes);
        if (Gmp.mpz_cmp(value, reference) != 0)
            throw new InvalidOperationException("Import disagrees with GMP.");
        byte[] destination = new byte[width];
        Array.Fill(destination, (byte)0xab);
        if (!Gmp.TryWriteMagnitudeBigEndian(value, destination))
            throw new InvalidOperationException("The magnitude fits the padded destination.");
        return destination;
    }

    [Test]
    [Arguments("0400")]
    [Arguments("010203040506070809000a0b0c0d0e0f")]
    public async Task Should_export_from_mpz_t(string value)
    {
        nuint count;
        int dataLength = value.Length / 2;
        string dataHex;

        unsafe
        {
            using var x = mpz_t.Create(value, 16);
            Span<byte> data = stackalloc byte[value.Length / 2];

            fixed (byte* ptr = &MemoryMarshal.GetReference(data))
                Gmp.mpz_export(ptr, out count, 1, 1, 1, nuint.Zero, x);

            dataHex = Convert.ToHexStringLower(data);
        }

        await Assert.That((int)count).IsEqualTo(dataLength);
        await Assert.That(value).IsEqualTo(dataHex);
    }

    [Test]
    [Arguments("0400")]
    [Arguments("010203040506070809000a0b0c0d0e0f")]
    public async Task Should_import_to_mpz_t(string value)
    {
        string? actualValue;

        unsafe
        {
            Span<byte> import = Convert.FromHexString(value);
            using var x = mpz_t.Create();

            fixed (byte* ptr = &MemoryMarshal.GetReference(import))
                Gmp.mpz_import(x, (nuint)import.Length, 1, 1, 1, nuint.Zero, ptr);

            actualValue = Gmp.mpz_get_str(null, 16, x);
        }

        await Assert.That(actualValue?.PadLeft(value.Length, '0')).IsEqualTo(value);
    }
}
