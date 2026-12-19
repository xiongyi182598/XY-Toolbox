using System.Runtime.CompilerServices;

namespace ReviewTool.UI;

public sealed class LlmProfileItem
{
	private string _003CName_003Ek__BackingField;

	private string _003CBaseUrl_003Ek__BackingField;

	private string _003CModel_003Ek__BackingField;

	private string _003CApiKey_003Ek__BackingField;

	private string _003CWebsiteUrl_003Ek__BackingField;

	private bool _003CIsBuiltIn_003Ek__BackingField;

	[SpecialName]
	public string get_Name()
	{
		return _003CName_003Ek__BackingField;
	}

	[SpecialName]
	public void set_Name(string value)
	{
		_003CName_003Ek__BackingField = value;
	}

	[SpecialName]
	public string get_BaseUrl()
	{
		return _003CBaseUrl_003Ek__BackingField;
	}

	[SpecialName]
	public void set_BaseUrl(string value)
	{
		_003CBaseUrl_003Ek__BackingField = value;
	}

	[SpecialName]
	public string get_Model()
	{
		return _003CModel_003Ek__BackingField;
	}

	[SpecialName]
	public void set_Model(string value)
	{
		_003CModel_003Ek__BackingField = value;
	}

	[SpecialName]
	public string get_ApiKey()
	{
		return _003CApiKey_003Ek__BackingField;
	}

	[SpecialName]
	public void set_ApiKey(string value)
	{
		_003CApiKey_003Ek__BackingField = value;
	}

	[SpecialName]
	public string get_WebsiteUrl()
	{
		return _003CWebsiteUrl_003Ek__BackingField;
	}

	[SpecialName]
	public void set_WebsiteUrl(string value)
	{
		_003CWebsiteUrl_003Ek__BackingField = value;
	}

	[SpecialName]
	public bool get_IsBuiltIn()
	{
		return _003CIsBuiltIn_003Ek__BackingField;
	}

	[SpecialName]
	public void set_IsBuiltIn(bool value)
	{
		_003CIsBuiltIn_003Ek__BackingField = value;
	}

	public override string ToString()
	{
		string text = ((!string.IsNullOrEmpty(get_ApiKey())) ? " [已配Key]" : "");
		return get_Name() + text;
	}
}
