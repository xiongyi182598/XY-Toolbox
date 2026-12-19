using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace ReviewTool.UI;

internal static class LlmProfileStorage
{
	[SpecialName]
	private static string get_ProfilesPath()
	{
		return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XY_ReviewTool"), "llm_profiles.dat");
	}

	[SpecialName]
	private static string get_LlmConfigPath()
	{
		return Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XY_ReviewTool"), "llm_config.json");
	}

	public static List<LlmProfileItem> LoadProfiles()
	{
		List<LlmProfileItem> list = new List<LlmProfileItem>();
		try
		{
			if (!File.Exists(get_ProfilesPath()))
			{
				return list;
			}
			string[] array = File.ReadAllLines(get_ProfilesPath(), Encoding.UTF8);
			foreach (string text in array)
			{
				if (!string.IsNullOrWhiteSpace(text))
				{
					string[] array2 = text.Split('\t');
					if (array2.Length >= 4)
					{
						LlmProfileItem llmProfileItem = new LlmProfileItem();
						llmProfileItem.set_Name(array2[0]);
						llmProfileItem.set_BaseUrl(array2[1]);
						llmProfileItem.set_Model(array2[2]);
						llmProfileItem.set_ApiKey(array2[3]);
						llmProfileItem.set_WebsiteUrl((array2.Length > 4) ? array2[4] : string.Empty);
						llmProfileItem.set_IsBuiltIn(array2.Length > 5 && array2[5] == "1");
						list.Add(llmProfileItem);
					}
				}
			}
		}
		catch
		{
		}
		return list;
	}

	public static void SaveProfiles(List<LlmProfileItem> items)
	{
		try
		{
			string directoryName = Path.GetDirectoryName(get_ProfilesPath());
			if (!string.IsNullOrEmpty(directoryName) && !Directory.Exists(directoryName))
			{
				Directory.CreateDirectory(directoryName);
			}
			StringBuilder stringBuilder = new StringBuilder();
			foreach (LlmProfileItem item in items)
			{
				stringBuilder.Append(Sanitize(item.get_Name())).Append('\t').Append(Sanitize(item.get_BaseUrl()))
					.Append('\t')
					.Append(Sanitize(item.get_Model()))
					.Append('\t')
					.Append(Sanitize(item.get_ApiKey()))
					.Append('\t')
					.Append(Sanitize(item.get_WebsiteUrl()))
					.Append('\t')
					.Append(item.get_IsBuiltIn() ? "1" : "0")
					.AppendLine();
			}
			File.WriteAllText(get_ProfilesPath(), stringBuilder.ToString(), Encoding.UTF8);
		}
		catch
		{
		}
	}

	private static string ExtractJsonString(string json, string key)
	{
		if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
		{
			return string.Empty;
		}
		int num = json.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
		if (num < 0)
		{
			return string.Empty;
		}
		int num2 = json.IndexOf(':', num);
		if (num2 < 0)
		{
			return string.Empty;
		}
		int num3 = json.IndexOf('"', num2 + 1);
		if (num3 < 0)
		{
			return string.Empty;
		}
		int num4 = json.IndexOf('"', num3 + 1);
		if (num4 <= num3)
		{
			return string.Empty;
		}
		return json.Substring(num3 + 1, num4 - num3 - 1).Trim();
	}

	private static bool ExtractJsonBool(string json, string key)
	{
		if (string.IsNullOrEmpty(json) || string.IsNullOrEmpty(key))
		{
			return false;
		}
		int num = json.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
		if (num < 0)
		{
			return false;
		}
		int num2 = json.IndexOf(':', num);
		if (num2 < 0)
		{
			return false;
		}
		return json.Substring(num2 + 1).TrimStart().StartsWith("true", StringComparison.OrdinalIgnoreCase);
	}

	public static void ReadCurrentSummary(out bool enabled, out string model, out bool hasKey)
	{
		enabled = false;
		model = string.Empty;
		hasKey = false;
		try
		{
			if (File.Exists(get_LlmConfigPath()))
			{
				string json = File.ReadAllText(get_LlmConfigPath(), Encoding.UTF8);
				enabled = ExtractJsonBool(json, "enabled");
				model = ExtractJsonString(json, "model");
				string value = ExtractJsonString(json, "api_key");
				hasKey = !string.IsNullOrEmpty(value);
			}
		}
		catch
		{
		}
	}

	public static string ReadCurrentActiveKeyFromLlmConfig()
	{
		try
		{
			if (!File.Exists(get_LlmConfigPath()))
			{
				return string.Empty;
			}
			return ExtractJsonString(File.ReadAllText(get_LlmConfigPath(), Encoding.UTF8), "api_key");
		}
		catch
		{
			return string.Empty;
		}
	}

	private static string Sanitize(string s)
	{
		if (string.IsNullOrEmpty(s))
		{
			return string.Empty;
		}
		return s.Replace("\t", " ").Replace("\r", "").Replace("\n", "");
	}
}
