using System;
using System.Collections.Generic;
using System.Numerics;
using System.Security.Cryptography;

namespace MChub.Bedrock.Hook;

/// <summary>
/// 纯托管实现的 ECDSA P-256 签名器。
/// Wine 的 bcrypt 在本项目的构建里没有 GnuTLS 支持，ECDsa.Create/ImportParameters
/// 会直接抛异常，导致 Hook 无法导入会话私钥；这里自行做曲线运算，绕开 CNG。
/// </summary>
internal sealed class P256Signer
{
	private static readonly BigInteger Prime = ParseHex("0ffffffff00000001000000000000000000000000ffffffffffffffffffffffff");

	private static readonly BigInteger Order = ParseHex("0ffffffff00000000ffffffffffffffffbce6faada7179e84f3b9cac2fc632551");

	private static readonly BigInteger CurveA = Prime - 3;

	private static readonly BigInteger CurveB = ParseHex("05ac635d8aa3a93e7b3ebbd55769886bc651d06b0cc53b0f63bce3c3e27d2604b");

	private static readonly BigInteger GeneratorX = ParseHex("06b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296");

	private static readonly BigInteger GeneratorY = ParseHex("04fe342e2fe1a7f9b8ee7eb4a7c0f9e162bce33576b315ececbb6406837bf51f5");

	private readonly BigInteger _d;

	/// <summary>雅可比坐标下的点，Z=0 表示无穷远点。</summary>
	private readonly struct Jacobian
	{
		public readonly BigInteger X;

		public readonly BigInteger Y;

		public readonly BigInteger Z;

		public Jacobian(BigInteger x, BigInteger y, BigInteger z)
		{
			X = x;
			Y = y;
			Z = z;
		}

		public bool IsInfinity => Z.IsZero;
	}

	private P256Signer(BigInteger d)
	{
		_d = d;
	}

	/// <summary>从 32 字节 X/Y/D 构造；返回 null 表示私钥不合法。</summary>
	public static P256Signer? Create(byte[] x, byte[] y, byte[] d)
	{
		if (x.Length != 32 || y.Length != 32 || d.Length != 32)
		{
			return null;
		}
		BigInteger scalar = new BigInteger(d, isUnsigned: true, isBigEndian: true);
		BigInteger px = new BigInteger(x, isUnsigned: true, isBigEndian: true);
		BigInteger py = new BigInteger(y, isUnsigned: true, isBigEndian: true);
		if (scalar.IsZero || scalar >= Order)
		{
			return null;
		}
		if (!IsOnCurve(px, py))
		{
			return null;
		}
		P256Signer signer = new P256Signer(scalar);
		// 公钥必须与私钥匹配，避免把错误的 blob 当成有效会话。
		if (!signer.ScalarMultiplyBaseAffine(scalar).Equals((px, py)))
		{
			return null;
		}
		return signer;
	}

	/// <summary>对 SHA-256 摘要签名，输出 64 字节 r||s（P1363）。</summary>
	public byte[] SignHash(ReadOnlySpan<byte> digest)
	{
		BigInteger z = new BigInteger(digest, isUnsigned: true, isBigEndian: true);
		Span<byte> random = stackalloc byte[32];
		for (int attempt = 0; attempt < 32; attempt++)
		{
			RandomNumberGenerator.Fill(random);
			BigInteger k = new BigInteger(random, isUnsigned: true, isBigEndian: true);
			if (k.IsZero || k >= Order)
			{
				continue;
			}
			(BigInteger rx, _) = ScalarMultiplyBaseAffine(k);
			BigInteger r = BigInteger.Remainder(rx, Order);
			if (r.IsZero)
			{
				continue;
			}
			BigInteger s = BigInteger.Remainder(ModInverse(k, Order) * (z + r * _d), Order);
			if (s.IsZero)
			{
				continue;
			}
			// 统一成低 S 形式，部分校验方要求。
			if (s > Order / 2)
			{
				s = Order - s;
			}
			byte[] signature = new byte[64];
			WriteBigEndian(r, signature.AsSpan(0, 32));
			WriteBigEndian(s, signature.AsSpan(32, 32));
			return signature;
		}
		throw new CryptographicException("unable to produce a signature");
	}

	private static bool IsOnCurve(BigInteger x, BigInteger y)
	{
		if (x.Sign < 0 || x >= Prime || y.Sign < 0 || y >= Prime)
		{
			return false;
		}
		BigInteger left = BigInteger.Remainder(y * y, Prime);
		BigInteger right = BigInteger.Remainder(x * x * x + CurveA * x + CurveB, Prime);
		return left == right;
	}

	private (BigInteger X, BigInteger Y) ScalarMultiplyBaseAffine(BigInteger scalar)
	{
		Jacobian accumulator = new Jacobian(BigInteger.Zero, BigInteger.One, BigInteger.Zero);
		Jacobian addend = new Jacobian(GeneratorX, GeneratorY, BigInteger.One);
		BigInteger k = scalar;
		while (k.Sign > 0)
		{
			if (!(k & BigInteger.One).IsZero)
			{
				accumulator = Add(accumulator, addend);
			}
			addend = Double(addend);
			k >>= 1;
		}
		return ToAffine(accumulator);
	}

	private static Jacobian Double(Jacobian point)
	{
		if (point.IsInfinity || point.Y.IsZero)
		{
			return new Jacobian(BigInteger.Zero, BigInteger.One, BigInteger.Zero);
		}
		BigInteger y2 = BigInteger.Remainder(point.Y * point.Y, Prime);
		BigInteger s = BigInteger.Remainder(4 * point.X * y2, Prime);
		BigInteger m = BigInteger.Remainder(3 * (point.X - point.Z * point.Z) * (point.X + point.Z * point.Z), Prime);
		BigInteger x3 = BigInteger.Remainder(m * m - 2 * s, Prime);
		BigInteger y3 = BigInteger.Remainder(m * (s - x3) - 8 * y2 * y2, Prime);
		BigInteger z3 = BigInteger.Remainder(2 * point.Y * point.Z, Prime);
		return new Jacobian(x3, y3, z3);
	}

	private static Jacobian Add(Jacobian left, Jacobian right)
	{
		if (left.IsInfinity)
		{
			return right;
		}
		if (right.IsInfinity)
		{
			return left;
		}
		BigInteger z1z1 = BigInteger.Remainder(left.Z * left.Z, Prime);
		BigInteger z2z2 = BigInteger.Remainder(right.Z * right.Z, Prime);
		BigInteger u1 = BigInteger.Remainder(left.X * z2z2, Prime);
		BigInteger u2 = BigInteger.Remainder(right.X * z1z1, Prime);
		BigInteger s1 = BigInteger.Remainder(left.Y * right.Z * z2z2, Prime);
		BigInteger s2 = BigInteger.Remainder(right.Y * left.Z * z1z1, Prime);
		if (u1 == u2)
		{
			return s1 == s2 ? Double(left) : new Jacobian(BigInteger.Zero, BigInteger.One, BigInteger.Zero);
		}
		BigInteger h = BigInteger.Remainder(u2 - u1, Prime);
		BigInteger i = BigInteger.Remainder(4 * h * h, Prime);
		BigInteger j = BigInteger.Remainder(h * i, Prime);
		BigInteger r = BigInteger.Remainder(2 * (s2 - s1), Prime);
		BigInteger v = BigInteger.Remainder(u1 * i, Prime);
		BigInteger x3 = BigInteger.Remainder(r * r - j - 2 * v, Prime);
		BigInteger y3 = BigInteger.Remainder(r * (v - x3) - 2 * s1 * j, Prime);
		BigInteger z3 = BigInteger.Remainder(((left.Z + right.Z) * (left.Z + right.Z) - z1z1 - z2z2) * h, Prime);
		return new Jacobian(x3, y3, z3);
	}

	private static (BigInteger X, BigInteger Y) ToAffine(Jacobian point)
	{
		if (point.IsInfinity)
		{
			return (BigInteger.Zero, BigInteger.Zero);
		}
		BigInteger zInv = ModInverse(point.Z, Prime);
		BigInteger zInv2 = BigInteger.Remainder(zInv * zInv, Prime);
		return (BigInteger.Remainder(point.X * zInv2, Prime),
			BigInteger.Remainder(point.Y * zInv2 * zInv, Prime));
	}

	private static BigInteger ModInverse(BigInteger value, BigInteger modulus)
	{
		BigInteger normalized = BigInteger.Remainder(value, modulus);
		if (normalized.Sign < 0)
		{
			normalized += modulus;
		}
		return BigInteger.ModPow(normalized, modulus - 2, modulus);
	}

	private static void WriteBigEndian(BigInteger value, Span<byte> destination)
	{
		byte[] bytes = value.ToByteArray(isUnsigned: true, isBigEndian: true);
		destination.Clear();
		bytes.CopyTo(destination.Slice(destination.Length - bytes.Length));
	}

	private static BigInteger ParseHex(string hex) =>
		BigInteger.Parse(hex, System.Globalization.NumberStyles.HexNumber);
}
