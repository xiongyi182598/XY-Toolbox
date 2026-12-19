using System;
using System.Text;

namespace CadDynamicIsland
{
    /// <summary>
    /// 轻量级汉字转拼音首字母工具（零外部依赖，基于 GB2312 编码区间查表 + 高频工程多音字修正）
    /// </summary>
    public static class PinyinHelper
    {
        private static readonly int[] AreaCodes =
        {
            1601, 1637, 1833, 2078, 2274, 2302, 2433, 2594, 2787, 3106, 3212,
            3472, 3635, 3722, 3730, 3858, 4027, 4086, 4390, 4558, 4684, 4925,
            5249, 5590
        };

        private static readonly char[] InitialLetters =
        {
            'a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'j', 'k', 'l',
            'm', 'n', 'o', 'p', 'q', 'r', 's', 't', 'w', 'x', 'y', 'z'
        };

        private static readonly Encoding Gb2312Encoding;

        static PinyinHelper()
        {
            try
            {
                Gb2312Encoding = Encoding.GetEncoding("GB2312");
            }
            catch
            {
                Gb2312Encoding = null;
            }
        }

        /// <summary>
        /// 获取字符串的拼音首字母小写串（保留英文字母与数字，自动忽略符号）
        /// </summary>
        public static string GetInitials(string text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            StringBuilder sb = new StringBuilder(text.Length);
            foreach (char ch in text)
            {
                if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9'))
                {
                    sb.Append(char.ToLowerInvariant(ch));
                }
                else if (ch >= 0x4e00 && ch <= 0x9fa5)
                {
                    char py = GetSingleCharInitial(ch);
                    if (py != '\0')
                    {
                        sb.Append(py);
                    }
                }
            }
            return sb.ToString();
        }

        private static char GetSingleCharInitial(char ch)
        {
            // 施工图/CAD 高频易错或多音/生僻字兜底映射
            switch (ch)
            {
                case '重': return 'c';
                case '长': return 'c';
                case '行': return 'x';
                case '调': return 't';
                case '参': return 'c';
                case '标': return 'b';
                case '注': return 'z';
                case '中': return 'z';
                case '心': return 'x';
                case '线': return 'x';
                case '轴': return 'z';
                case '墙': return 'q';
                case '柱': return 'z';
                case '梁': return 'l';
                case '板': return 'b';
                case '门': return 'm';
                case '窗': return 'c';
                case '块': return 'k';
                case '层': return 'c';
                case '图': return 't';
                case '视': return 's';
                case '口': return 'k';
                case '刷': return 's';
                case '改': return 'g';
                case '删': return 's';
                case '复': return 'f';
                case '制': return 'z';
                case '移': return 'y';
                case '动': return 'd';
                case '旋': return 'x';
                case '转': return 'z';
                case '镜': return 'j';
                case '像': return 'x';
                case '缩': return 's';
                case '放': return 'f';
                case '填': return 't';
                case '充': return 'c';
                case '文': return 'w';
                case '字': return 'z';
                case '高': return 'g';
                case '宽': return 'k';
                case '对': return 'd';
                case '齐': return 'q';
                case '合': return 'h';
                case '并': return 'b';
                case '清': return 'q';
                case '理': return 'l';
                case '导': return 'd';
                case '出': return 'c';
                case '入': return 'r';
                case '批': return 'p';
                case '量': return 'l';
                case '打': return 'd';
                case '印': return 'y';
                case '布': return 'b';
                case '局': return 'j';
                case '模': return 'm';
                case '型': return 'x';
                case '引': return 'y';
                case '索': return 's';
                case '详': return 'x';
                case '大': return 'd';
                case '样': return 'y';
                case '天': return 't';
                case '花': return 'h';
                case '地': return 'd';
                case '面': return 'm';
                case '立': return 'l';
                case '剖': return 'p';
                case '节': return 'j';
                case '点': return 'd';
                case '锁': return 's';
                case '定': return 'd';
                case '解': return 'j';
                case '冻': return 'd';
                case '隐': return 'y';
                case '藏': return 'c';
                case '隔': return 'g';
                case '离': return 'l';
                case '穿': return 'c';
                case '透': return 't';
                case '炸': return 'z';
                case '开': return 'k';
                case '归': return 'g';
                case '零': return 'l';
                case '置': return 'z';
                case '灰': return 'h';
                case '翻': return 'f';
                case '正': return 'z';
                case '反': return 'f';
                case '测': return 'c';
                case '距': return 'j';
                case '积': return 'j';
                case '周': return 'z';
                case '边': return 'b';
                case '界': return 'j';
                case '修': return 'x';
                case '剪': return 'j';
                case '延': return 'y';
                case '伸': return 's';
                case '拉': return 'l';
                case '偏': return 'p';
                case '倒': return 'd';
                case '角': return 'j';
                case '圆': return 'y';
                case '弧': return 'h';
                case '多': return 'd';
                case '段': return 'd';
                case '矩': return 'j';
                case '形': return 'x';
                case '云': return 'y';
                case '检': return 'j';
                case '查': return 'c';
                case '审': return 's';
                case '计': return 'j';
                case '统': return 't';
                case '表': return 'b';
                case '格': return 'g';
                case '拆': return 'c';
                case '附': return 'f';
                case '着': return 'z';
                case '载': return 'z';
                case '管': return 'g';
                case '槽': return 'c';
                case '桥': return 'q';
                case '架': return 'j';
                case '风': return 'f';
                case '水': return 's';
                case '电': return 'd';
                case '灯': return 'd';
                case '具': return 'j';
                case '座': return 'z';
                case '给': return 'g';
                case '排': return 'p';
                case '暖': return 'n';
                case '通': return 't';
                case '消': return 'x';
                case '防': return 'f';
            }

            if (Gb2312Encoding == null)
            {
                return '\0';
            }

            byte[] bytes = Gb2312Encoding.GetBytes(new[] { ch });
            if (bytes.Length != 2)
            {
                return '\0';
            }

            int high = bytes[0];
            int low = bytes[1];
            if (high < 0xB0 || high > 0xF7 || low < 0xA1 || low > 0xFE)
            {
                return '\0';
            }

            int code = (high - 160) * 100 + (low - 160);
            for (int i = 0; i < InitialLetters.Length; i++)
            {
                if (code >= AreaCodes[i] && code < AreaCodes[i + 1])
                {
                    return InitialLetters[i];
                }
            }
            return '\0';
        }
    }
}
