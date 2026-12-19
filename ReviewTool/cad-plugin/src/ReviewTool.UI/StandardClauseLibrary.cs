using System.Text;
using System.Text.RegularExpressions;

namespace ReviewTool.UI;

public static class StandardClauseLibrary
{
	public static string Lookup(string stdCode, string contextHint)
	{
		string text = NormalizeCode(stdCode);
		string ctx = (contextHint ?? string.Empty).Replace(" ", "");
		if (text.Contains("50222"))
		{
			return LookupGb50222(ctx);
		}
		if (text.Contains("55037"))
		{
			return LookupGb55037(ctx);
		}
		if (text.Contains("50325"))
		{
			return LookupGb50325(ctx);
		}
		if (text.Contains("50210"))
		{
			return LookupGb50210(ctx);
		}
		if (text.Contains("50763") || text.Contains("55019"))
		{
			return LookupAccessible(ctx);
		}
		if (text.Contains("55015") || text.Contains("50189") || text.Contains("50176"))
		{
			return LookupEnergy(ctx);
		}
		if (text.Contains("50016"))
		{
			return LookupGb50016(ctx);
		}
		return string.Empty;
	}

	private static string NormalizeCode(string stdCode)
	{
		if (string.IsNullOrEmpty(stdCode))
		{
			return string.Empty;
		}
		return Regex.Replace(stdCode.ToUpperInvariant(), "[\\s－-]+", "");
	}

	private static string LookupGb50222(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		bool flag = false;
		if (ctx.Contains("3章") || ctx.Contains("3.0") || ctx.Contains("燃烧性能等级") || ctx.Contains("分类和分级") || ctx.Contains("材料分级"))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 第3章 装修材料的分类和分级】");
			stringBuilder.AppendLine("3.0.1 装修材料按其使用部位和功能，可划分为顶棚装修材料、墙面装修材料、地面装修材料、隔断装修材料、固定家具、装饰织物、其他装修装饰材料七类。");
			stringBuilder.AppendLine("3.0.2 装修材料按其燃烧性能应划分为四级：");
			stringBuilder.AppendLine("  • A 级：不燃性（如石材、瓷砖、金属、纸面石膏板、硅酸钙板、玻镁板、玻璃、无机涂料等）");
			stringBuilder.AppendLine("  • B1 级：难燃性（如阻燃胶合板、难燃木饰面、B1级软包/硬包、难燃壁纸/地毯等）");
			stringBuilder.AppendLine("  • B2 级：可燃性（如普通天然木材、未经阻燃处理的木地板、普通墙布/地毯等）");
			stringBuilder.AppendLine("  • B3 级：易燃性（建筑内部装修不得违规采用）");
			stringBuilder.AppendLine("  ※ 注：规范编号仅允许大写 A、B1、B2、B3，不得简写为 b/B/C/D。");
			stringBuilder.AppendLine();
		}
		if (ctx.Contains("4章") || ctx.Contains("4.0") || ctx.Contains("特别场所") || ctx.Contains("楼梯间") || ctx.Contains("消防控制室") || ctx.Contains("无窗房间"))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 第4章 特别场所（强制性/重点条文）】");
			stringBuilder.AppendLine("• 4.0.1（强条）疏散楼梯间和前室的顶棚、墙面和地面均应采用 A 级装修材料。");
			stringBuilder.AppendLine("• 4.0.2（强条）建筑物内设有地下室、消防水泵房、排烟机房、固定灭火系统钢瓶间、配电室、变压器室、通风和空调机房等，其内部所有装修均应采用 A 级装修材料。");
			stringBuilder.AppendLine("• 4.0.3 消防控制室等重要房间，其顶棚和墙面应采用 A 级装修材料，地面及其他装修应采用不低于 B1 级的装修材料。");
			stringBuilder.AppendLine("• 4.0.4 无窗房间内部装修材料的燃烧性能等级，除 A 级外，应在表 5.1.1、表 5.2.1、表 5.3.1、表 6.0.1 规定的基础上提高一级。");
			stringBuilder.AppendLine("• 4.0.5 图书室、资料室、档案室和存放文物的房间，其顶棚、墙面应采用 A 级装修材料，地面应采用不低于 B1 级的装修材料。");
			stringBuilder.AppendLine("• 4.0.10 疏散走道和安全出口的门厅，其顶棚应采用 A 级装修材料，其他部位应采用不低于 B1 级的装修材料。");
			stringBuilder.AppendLine();
		}
		if (ctx.Contains("5.1.1") || ctx.Contains("5章") || ctx.Contains("多层") || ctx.Contains("单层") || (!ctx.Contains("5.2") && !ctx.Contains("5.3") && !flag))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 5.1.1 单层、多层民用建筑（强条）】");
			stringBuilder.AppendLine("5.1.1 单层、多层民用建筑内部各部位装修材料的燃烧性能等级，不应低于表 5.1.1 的规定：");
			stringBuilder.AppendLine("  [表 5.1.1 常用场所摘录]（顶棚 | 墙面 | 地面 | 隔断 | 固定家具 | 窗帘 | 其他）：");
			stringBuilder.AppendLine("  • 15 办公场所-设置送回风道(管)的集中空气调节系统：A | B1 | B1 | B1 | B2 | B2 | B2");
			stringBuilder.AppendLine("  • 15 办公场所-其他：B1 | B1 | B2 | B2 | B2 | - | -");
			stringBuilder.AppendLine("  • 16 其他公共场所：B1 | B1 | B2 | B2 | B2 | - | -");
			stringBuilder.AppendLine("  • 商店营业厅（每层>1500㎡或总>3000㎡）：A | B1 | B1 | B1 | B1 | - | -");
			stringBuilder.AppendLine("  • 餐厅/旅馆客房（>100间或设集中空调）：A | B1 | B1 | B1 | B2 | B2 | B2");
			stringBuilder.AppendLine("  • 5.1.2 除歌舞娱乐、存放文物等外，单/多层民用建筑设有自动喷水灭火系统时，除顶棚外，其他部位可降低一级；同时设有火灾自动报警+自动喷水灭火系统时，顶棚也可降低一级（但不得低于B1）。");
			stringBuilder.AppendLine();
		}
		if (ctx.Contains("5.2.1") || ctx.Contains("高层") || ctx.Contains("5章"))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 5.2.1 高层民用建筑（强条）】");
			stringBuilder.AppendLine("5.2.1 高层民用建筑内部各部位装修材料的燃烧性能等级，不应低于表 5.2.1 的规定：");
			stringBuilder.AppendLine("  [表 5.2.1 常用场所摘录]（顶棚 | 墙面 | 地面 | 隔断 | 固定家具 | 窗帘 | 其他）：");
			stringBuilder.AppendLine("  • 办公场所（一类高层）：A | A | B1 | B1 | B2 | B2 | B2");
			stringBuilder.AppendLine("  • 办公场所（二类高层）：A | B1 | B1 | B1 | B2 | B2 | B2");
			stringBuilder.AppendLine("  • 旅馆客房/餐厅（高层）：A | B1 | B1 | B1 | B2 | B2 | B2");
			stringBuilder.AppendLine("  • 商店营业厅（高层）：A | A | B1 | B1 | B1 | - | -");
			stringBuilder.AppendLine("  • 5.2.3（放宽条件）当高层建筑设有火灾自动报警系统和自动喷水灭火系统时，除100m以上超高层及特别场所外，部分部位（顶棚除外）可按表5.2.1降低一级。");
			stringBuilder.AppendLine();
		}
		if (ctx.Contains("5.3.1") || ctx.Contains("地下"))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 5.3.1 地下民用建筑（强条）】");
			stringBuilder.AppendLine("5.3.1 地下民用建筑内部各部位装修材料的燃烧性能等级，不应低于表 5.3.1 的规定：");
			stringBuilder.AppendLine("  • 商场、餐厅、办公、旅馆等地下公共场所：顶棚 A、墙面 A、地面 B1（或 A）、隔断 A/B1；");
			stringBuilder.AppendLine("  • 5.3.2 地下民用建筑内的疏散走道和安全出口门厅，其顶棚、墙面和地面均应采用 A 级装修材料。");
			stringBuilder.AppendLine("  • 5.3.4 地下民用建筑的装修材料燃烧性能等级严禁擅自降低（无喷淋放宽条文）。");
			stringBuilder.AppendLine();
		}
		if (ctx.Contains("6.0") || ctx.Contains("6章") || ctx.Contains("厂房"))
		{
			flag = true;
			stringBuilder.AppendLine("【GB 50222-2017 6.0.1 厂房和仓库】");
			stringBuilder.AppendLine("6.0.1（强条）厂房内部各部位装修材料的燃烧性能等级，不应低于表 6.0.1 的规定（甲/乙类厂房及办公室：顶棚A、墙面A、地面A/B1；丙类：顶棚A、墙面B1、地面B1）。");
		}
		return stringBuilder.ToString().Trim();
	}

	private static string LookupGb55037(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【《建筑防火通用规范》GB 55037-2022（全文强制性工程建设规范）】");
		stringBuilder.AppendLine("• 7.1.1 建筑内部装修不应擅自减少、拆除、遮挡消防设施、疏散指示标志、安全出口、疏散出口、疏散走道和防火分区。");
		stringBuilder.AppendLine("• 7.1.2 建筑内部装修应符合《建筑内部装修设计防火规范》GB 50222 对各部位材料燃烧性能等级的强制要求，且施工中的防火封堵、隐蔽部位防火处理应满足设计及规范要求。");
		stringBuilder.AppendLine("• 6.1~6.4 安全疏散：疏散门应向疏散方向开启（人数>60人或甲乙丙类场所）；疏散走道净宽度不应小于 1.10m（公共建筑通常≥1.20m~1.40m）；任何装修构筑物不得占用或缩减原疏散净宽。");
		stringBuilder.AppendLine("• 4.1~4.3 防火分隔：严禁随意打通防火墙或防火隔墙；管道及桥架穿越防火隔墙、楼板处的孔隙应采用防火封堵材料严密封堵。");
		return stringBuilder.ToString().Trim();
	}

	private static string LookupGb50325(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【《民用建筑工程室内环境污染控制标准》GB 50325-2020】");
		stringBuilder.AppendLine("• 1.0.4 民用建筑工程分类：");
		stringBuilder.AppendLine("  - I 类民用建筑：住宅、居住功能公寓、医院病房、老年人照料房屋设施、幼儿园、学校教室、学生宿舍等。");
		stringBuilder.AppendLine("  - II 类民用建筑：办公楼、商店、旅馆、文化娱乐场所、书店、图书馆、展览馆、体育馆、公共交通等候室、餐厅等。");
		stringBuilder.AppendLine("• 3.2~3.4 材料环保强制要求（强条）：");
		stringBuilder.AppendLine("  - I 类建筑室内装修严禁使用溶剂型涂料、溶剂型胶粘剂，木质人造板游离甲醛释放量应达到 E1 级（≤0.124mg/m³）。");
		stringBuilder.AppendLine("  - 天然花岗岩石材、瓷质砖等无机非金属材料需满足放射性限量 A 类要求。");
		stringBuilder.AppendLine("• 6.0.4 室内空气污染物浓度限量（I类 / II类）：甲醛 ≤0.07 / ≤0.08 mg/m³；TVOC ≤0.45 / ≤0.50 mg/m³。");
		return stringBuilder.ToString().Trim();
	}

	private static string LookupGb50210(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【《建筑装饰装修工程质量验收标准》GB 50210-2018】");
		stringBuilder.AppendLine("• 3.1.5（强条）建筑装饰装修工程设计必须保证建筑物的结构安全和主要使用功能。当涉及主体和承重结构改动或增加荷载时，必须由原结构设计单位或具备相应资质的设计单位核查有关原始资料，对既有建筑结构的安全性进行核验、确认。");
		stringBuilder.AppendLine("• 7.1.12 吊顶工程：重型灯具、电扇及其他重型设备严禁安装在吊顶工程的龙骨上，必须增设独立吊杆。");
		stringBuilder.AppendLine("• 11.1.12 玻璃安装（强条）：建筑幕墙、玻璃隔断、落地窗、栏板及人员易撞击部位必须采用安全玻璃（钢化玻璃或夹层玻璃）。");
		return stringBuilder.ToString().Trim();
	}

	private static string LookupAccessible(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【无障碍设计核心条文（GB 50763-2012 / GB 55019-2021）】");
		stringBuilder.AppendLine("• 3.3 / 3.4 坡道与通道：轮椅坡道净宽 ≥1.00m（公共建筑 ≥1.20m），坡度 ≤1:12；通道净宽 ≥1.20m，门洞口净宽 ≥0.80m（平开门把手应采用杠杆式，安装高度 0.85~1.10m）。");
		stringBuilder.AppendLine("• 3.9 无障碍卫生间：内部应留有直径 ≥1.50m 的轮椅回转空间；坐便器两侧设水平及垂直安全抓杆（高 0.70m）；应设紧急求助呼叫按钮（距地 0.40~0.50m 与 1.10m 双位或拉绳式）。");
		return stringBuilder.ToString().Trim();
	}

	private static string LookupEnergy(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【建筑节能与照明相关条文（GB 55015-2021 / GB 50189-2015）】");
		stringBuilder.AppendLine("• 室内精装设计若不涉及建筑外围护结构（外墙保温、外门窗更换）改动，应明确说明“未改变原建筑外围护结构热工性能”；如涉及照明改造，照明功率密度（LPD）不应超过 GB 55015-2021 及 GB 50034 规定限值。");
		return stringBuilder.ToString().Trim();
	}

	private static string LookupGb50016(string ctx)
	{
		StringBuilder stringBuilder = new StringBuilder();
		stringBuilder.AppendLine("【《建筑设计防火规范》GB 50016-2014（2018年版）提示】");
		stringBuilder.AppendLine("• 注：原 GB 50016 中的强制性条文已自 2023-06-01 起被全文强制规范《建筑防火通用规范》GB 55037-2022 替代，设计说明引用时应同步列出 GB 55037-2022。");
		return stringBuilder.ToString().Trim();
	}
}
