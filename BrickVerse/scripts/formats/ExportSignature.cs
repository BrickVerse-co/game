// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace BrickVerse.Formats;

// The fixed-size base64 signature is the ZIP comment. All preceding bytes,
// including the central directory and comment length, are authenticated.
internal static class ExportSignature
{
	internal const int Length = 88;
	private const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEFfBzhUcnQVb9V43WaoCcOCmLjQ4TfxlOIUJMyeldUk9yteKa07NymPLqrBa67PEbHND+wzM6o95OUoaD2NaGDA==";

	internal static void Check(string digest, string signature)
	{
		using var key = ECDsa.Create();
		key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(PublicKey), out _);
		Span<byte> bytes = stackalloc byte[64];
		if (signature.Length != Length || !Convert.TryFromBase64String(signature, bytes, out int count) ||
			count != 64 || Convert.ToBase64String(bytes) != signature ||
			!key.VerifyData(Encoding.ASCII.GetBytes("BrickVerse.Export.v1:" + digest), bytes,
				HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
			throw new InvalidDataException("Invalid BrickVerse export signature.");
	}

	internal static void Verify(Stream input)
	{
		if (input.Length < Length + 22) throw new InvalidDataException("Unsigned BrickVerse export.");
		input.Position = 0;
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		byte[] buffer = new byte[131072];
		long remaining = input.Length - Length;
		while (remaining > 0)
		{
			int count = (int)Math.Min(buffer.Length, remaining);
			input.ReadExactly(buffer, 0, count);
			hash.AppendData(buffer, 0, count);
			remaining -= count;
		}
		input.ReadExactly(buffer, 0, Length);
		Check(Convert.ToHexStringLower(hash.GetHashAndReset()), Encoding.ASCII.GetString(buffer, 0, Length));
		input.Position = 0;
	}
}
