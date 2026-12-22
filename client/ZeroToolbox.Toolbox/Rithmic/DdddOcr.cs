using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace RithmicAutoRegister;

public sealed class DdddOcr : IDisposable
{
	private const string ModelRes = "RithmicAutoRegister.rithmicre.common_old.onnx";

	private const string CharsetRes = "RithmicAutoRegister.rithmicre.charset_old.txt";

	private readonly object _sync = new object();

	private readonly InferenceSession _session;

	private readonly string[] _charset;

	private readonly string _inputName;

	private bool _disposed;

	public bool IsReady => _session != null;

	public string LastDetail { get; private set; } = "";

	public static DdddOcr Create()
	{
		byte[] modelBytes = ReadEmbedded("RithmicAutoRegister.rithmicre.common_old.onnx");
		string charsetText = Encoding.UTF8.GetString(ReadEmbedded("RithmicAutoRegister.rithmicre.charset_old.txt"));
		return new DdddOcr(modelBytes, charsetText);
	}

	private DdddOcr(byte[] modelBytes, string charsetText)
	{
		//IL_00a2: Unknown result type (might be due to invalid IL or missing references)
		//IL_00ac: Expected Obj, but got Unknown
		//IL_0080: Unknown result type (might be due to invalid IL or missing references)
		//IL_0086: Expected Obj, but got Unknown
		List<string> list = new List<string>();
		using (StringReader stringReader = new StringReader(charsetText))
		{
			string item;
			while ((item = stringReader.ReadLine()) != null)
			{
				list.Add(item);
			}
		}
		while (list.Count > 0 && list[list.Count - 1].Length == 0)
		{
			list.RemoveAt(list.Count - 1);
		}
		_charset = list.ToArray();
		SessionOptions val = new SessionOptions();
		try
		{
			val.LogSeverityLevel = (OrtLoggingLevel)3;
		}
		catch
		{
		}
		try
		{
			val.AppendExecutionProvider_CPU(1);
		}
		catch
		{
		}
		_session = new InferenceSession(modelBytes, val);
		_inputName = _session.InputMetadata.Keys.First();
	}

	public string Recognize(byte[] pngBytes)
	{
		if (pngBytes == null || pngBytes.Length == 0)
		{
			return "";
		}
		try
		{
			using MemoryStream stream = new MemoryStream(pngBytes, writable: false);
			using Bitmap src = new Bitmap(stream);
			return Recognize(src);
		}
		catch
		{
			return "";
		}
	}

	public string Recognize(Bitmap src)
	{
		if (src == null)
		{
			return "";
		}
		lock (_sync)
		{
			try
			{
				using Bitmap src2 = AlphaToWhite(src);
				List<string> votes = new List<string>
				{
					RecognizeBitmap(src2),
					RecognizeBitmap(CropToContent(src2)),
					RecognizeBitmap(SquashThinStrokes(src2, 3)),
					RecognizeBitmap(SquashThinStrokes(src2, 4))
				};
				string lastDetail = string.Join("|", votes);
				LastDetail = lastDetail;
				List<string> list = votes.Where(IsPlausible).ToList();
				if (list.Count == 0)
				{
					return votes[0] ?? "";
				}
				return (from v in list
					group v by v into g
					orderby g.Count() descending, g.First() == votes[0] descending
					select g).First().Key;
			}
			catch
			{
				return "";
			}
		}
	}

	public static bool IsPlausible(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return false;
		}
		if (s.Length < 4 || s.Length > 6)
		{
			return false;
		}
		foreach (char c in s)
		{
			if ((c < 'a' || c > 'z') && (c < 'A' || c > 'Z') && (c < '0' || c > '9'))
			{
				return false;
			}
		}
		return true;
	}

	public static Bitmap AlphaToWhite(Bitmap src)
	{
		Bitmap bitmap = new Bitmap(src.Width, src.Height, PixelFormat.Format24bppRgb);
		using Graphics graphics = Graphics.FromImage(bitmap);
		graphics.Clear(Color.White);
		graphics.CompositingMode = CompositingMode.SourceOver;
		graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
		graphics.DrawImage(src, 0, 0, src.Width, src.Height);
		return bitmap;
	}

	public unsafe static Bitmap CropToContent(Bitmap src, int pad = 2)
	{
		int width = src.Width;
		int height = src.Height;
		int num = width;
		int num2 = height;
		int num3 = -1;
		int num4 = -1;
		BitmapData bitmapData = src.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
		try
		{
			for (int i = 0; i < height; i++)
			{
				byte* ptr = (byte*)(bitmapData.Scan0 + i * bitmapData.Stride);
				for (int j = 0; j < width; j++)
				{
					if (ptr[j * 3] < 200)
					{
						if (j < num)
						{
							num = j;
						}
						if (j > num3)
						{
							num3 = j;
						}
						if (i < num2)
						{
							num2 = i;
						}
						if (i > num4)
						{
							num4 = i;
						}
					}
				}
			}
		}
		finally
		{
			src.UnlockBits(bitmapData);
		}
		if (num3 < num)
		{
			return (Bitmap)src.Clone();
		}
		int num5 = Math.Max(0, num - pad);
		int num6 = Math.Max(0, num2 - pad);
		int width2 = Math.Min(width - num5, num3 - num + 1 + pad * 2);
		int height2 = Math.Min(height - num6, num4 - num2 + 1 + pad * 2);
		Bitmap bitmap = new Bitmap(width2, height2, PixelFormat.Format24bppRgb);
		using Graphics graphics = Graphics.FromImage(bitmap);
		graphics.Clear(Color.White);
		graphics.DrawImage(src, new Rectangle(0, 0, width2, height2), new Rectangle(num5, num6, width2, height2), GraphicsUnit.Pixel);
		return bitmap;
	}

	public unsafe static Bitmap SquashThinStrokes(Bitmap src, int maxThin)
	{
		int width = src.Width;
		int height = src.Height;
		bool[,] array = new bool[height, width];
		BitmapData bitmapData = src.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
		try
		{
			for (int i = 0; i < height; i++)
			{
				byte* ptr = (byte*)(bitmapData.Scan0 + i * bitmapData.Stride);
				for (int j = 0; j < width; j++)
				{
					array[i, j] = ptr[j * 3] < 128;
				}
			}
		}
		finally
		{
			src.UnlockBits(bitmapData);
		}
		int[,] array2 = new int[height, width];
		for (int k = 0; k < width; k++)
		{
			int l = 0;
			while (l < height)
			{
				if (array[l, k])
				{
					int num = l;
					for (; l < height && array[l, k]; l++)
					{
					}
					for (int m = num; m < l; m++)
					{
						array2[m, k] = l - num;
					}
				}
				else
				{
					l++;
				}
			}
		}
		Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format24bppRgb);
		BitmapData bitmapData2 = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
		try
		{
			for (int n = 0; n < height; n++)
			{
				byte* ptr2 = (byte*)(bitmapData2.Scan0 + n * bitmapData2.Stride);
				for (int num2 = 0; num2 < width; num2++)
				{
					byte b = byte.MaxValue;
					if (array[n, num2])
					{
						bool flag = array2[n, num2] <= maxThin;
						bool flag2 = false;
						if (flag)
						{
							for (int num3 = -4; num3 <= 4; num3++)
							{
								int num4 = n + num3;
								if (num4 >= 0 && num4 < height && array2[num4, num2] > maxThin + 2)
								{
									flag2 = true;
									break;
								}
							}
						}
						if (!flag || flag2)
						{
							b = 0;
						}
					}
					ptr2[num2 * 3] = b;
					ptr2[num2 * 3 + 1] = b;
					ptr2[num2 * 3 + 2] = b;
				}
			}
		}
		finally
		{
			bitmap.UnlockBits(bitmapData2);
		}
		return bitmap;
	}

	private unsafe string RecognizeBitmap(Bitmap src)
	{
		int num = Math.Max(1, (int)Math.Round((double)src.Width * 64.0 / (double)src.Height));
		if (num > 512)
		{
			num = 512;
		}
		float[] array = new float[64 * num];
		using Bitmap bitmap = new Bitmap(num, 64, PixelFormat.Format24bppRgb);
		using (Graphics graphics = Graphics.FromImage(bitmap))
		{
			graphics.CompositingMode = CompositingMode.SourceCopy;
			graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
			graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
			graphics.SmoothingMode = SmoothingMode.HighQuality;
			graphics.DrawImage(src, 0, 0, num, 64);
		}
		BitmapData bitmapData = bitmap.LockBits(new Rectangle(0, 0, num, 64), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
		try
		{
			int num2 = 0;
			for (int i = 0; i < 64; i++)
			{
				byte* ptr = (byte*)(bitmapData.Scan0 + i * bitmapData.Stride);
				for (int j = 0; j < num; j++)
				{
					float num3 = (0.299f * (float)(int)ptr[j * 3] + 0.587f * (float)(int)ptr[j * 3 + 1] + 0.114f * (float)(int)ptr[j * 3 + 2]) / 255f;
					array[num2++] = (num3 - 0.5f) / 0.5f;
				}
			}
		}
		finally
		{
			bitmap.UnlockBits(bitmapData);
		}
		DenseTensor<float> val = new DenseTensor<float>((Memory<float>)array, (ReadOnlySpan<int>)new int[4] { 1, 1, 64, num }, false);
		IDisposableReadOnlyCollection<DisposableNamedOnnxValue> val2 = _session.Run((IReadOnlyCollection<NamedOnnxValue>)new NamedOnnxValue[1] { NamedOnnxValue.CreateFromTensor<float>(_inputName, (Tensor<float>)(object)val) });
		try
		{
			return DecodeCtc(((NamedOnnxValue)((IEnumerable<DisposableNamedOnnxValue>)val2).First()).AsTensor<float>());
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
	}

	private string DecodeCtc(Tensor<float> output)
	{
		ReadOnlySpan<int> dimensions = output.Dimensions;
		int num;
		int num2;
		bool flag;
		if (dimensions.Length == 3)
		{
			if (dimensions[1] == 1)
			{
				num = dimensions[0];
				num2 = dimensions[2];
				flag = true;
			}
			else
			{
				num = dimensions[1];
				num2 = dimensions[2];
				flag = false;
			}
		}
		else
		{
			if (dimensions.Length != 2)
			{
				return "";
			}
			num = dimensions[0];
			num2 = dimensions[1];
			flag = true;
		}
		StringBuilder stringBuilder = new StringBuilder();
		int num3 = -1;
		for (int i = 0; i < num; i++)
		{
			int num4 = 0;
			float num5 = float.MinValue;
			for (int j = 0; j < num2; j++)
			{
				float num6 = (flag ? output[new int[3] { i, 0, j }] : output[new int[3] { 0, i, j }]);
				if (num6 > num5)
				{
					num5 = num6;
					num4 = j;
				}
			}
			if (num4 != num3)
			{
				num3 = num4;
				if (num4 > 0 && num4 < _charset.Length)
				{
					stringBuilder.Append(_charset[num4]);
				}
			}
		}
		return stringBuilder.ToString();
	}

	private static byte[] ReadEmbedded(string name)
	{
		Assembly assembly = typeof(DdddOcr).Assembly;
		using Stream stream = assembly.GetManifestResourceStream(name);
		if (stream == null)
		{
			throw new InvalidOperationException("缺少嵌入资源: " + name + "，可用: " + string.Join(",", assembly.GetManifestResourceNames()));
		}
		using MemoryStream memoryStream = new MemoryStream();
		stream.CopyTo(memoryStream);
		return memoryStream.ToArray();
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		try
		{
			InferenceSession session = _session;
			if (session != null)
			{
				session.Dispose();
			}
		}
		catch
		{
		}
	}
}
