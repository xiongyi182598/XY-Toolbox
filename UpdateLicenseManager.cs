using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Management;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace XY_Toolbox
{
    /// <summary>
    /// 远程更新授权管理模块（离线 RSA-2048 卡密验签 + 管理员口令 + DPAPI 本地持久化）
    /// </summary>
    public static class UpdateLicenseManager
    {
        // 仅嵌入 RSA-2048 公钥，私钥严格保留在本地离线签发工具中
        private const string RSA_PUBLIC_KEY_XML =
            "<RSAKeyValue><Modulus>wSN4mbrk2JYMpjy4vY4yNAQhao208txcxhuJh/aoYAedWo0N15VnwpgIvyowF1NY9j/45SWbUJ1FtzhsjAyXPs3HZWi03LgOpGH5ksoA8pylb8V3oL6vPsPAS3M8pbALDWu2htrYiv5DYOBg5CWDdwBPL30aP4z7DfqTeva8K2brYy7AYp8D//KOX2JIUR7UMe4iH5RAYYquFQEdQzm3rmqFwG7LyADmF9JXx082f0uJFA9aJzx2dojhvLfENcYuu67cRjls3i3JXlwGbvv20f+CKkJaFIjBiVQvELk3qpcB8aVnckLLe++oYykaRPxpGNBpVIjWNc/elaTS81I6KQ==</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";

        // 管理员口令加盐 SHA-256 摘要（不明文存储口令）
        private const string ADMIN_SALT = "XY_ADMIN_SALT_2026";
        private const string ADMIN_HASH = "69df92a5ec0ae8bd8c6a76c8eed9c1b16ecc8da4c7e17ca6259c1e7960ca4869";

        private static string _cachedMachineCode;

        private static string LicenseFilePath
        {
            get
            {
                string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(appData, "XY_Toolbox", "update_license.dat");
            }
        }

        /// <summary>
        /// 获取本机稳定硬件指纹（格式：XXXX-XXXX-XXXX）
        /// </summary>
        public static string GetMachineCode()
        {
            if (!string.IsNullOrEmpty(_cachedMachineCode))
            {
                return _cachedMachineCode;
            }

            string uuid = QueryWmiProperty("Win32_ComputerSystemProduct", "UUID");
            string cpuId = QueryWmiProperty("Win32_Processor", "ProcessorId");
            string diskSerial = QueryWmiProperty("Win32_LogicalDisk WHERE DeviceID='C:'", "VolumeSerialNumber");

            string raw = (uuid + "|" + cpuId + "|" + diskSerial).Trim('|');
            if (string.IsNullOrEmpty(raw))
            {
                raw = Environment.MachineName + "|" + Environment.UserName;
            }

            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes("XY_HWID_V1|" + raw));
                StringBuilder hex = new StringBuilder(12);
                for (int i = 0; i < 6; i++)
                {
                    hex.Append(hash[i].ToString("X2"));
                }
                string h = hex.ToString();
                _cachedMachineCode = string.Format("{0}-{1}-{2}",
                    h.Substring(0, 4),
                    h.Substring(4, 4),
                    h.Substring(8, 4));
                return _cachedMachineCode;
            }
        }

        private static string QueryWmiProperty(string wmiClassOrWhere, string propertyName)
        {
            try
            {
                string query = "SELECT " + propertyName + " FROM " + wmiClassOrWhere;
                using (ManagementObjectSearcher searcher = new ManagementObjectSearcher(query))
                using (ManagementObjectCollection results = searcher.Get())
                {
                    foreach (ManagementObject obj in results)
                    {
                        object val = obj[propertyName];
                        if (val != null)
                        {
                            string s = val.ToString().Trim();
                            if (!string.IsNullOrEmpty(s) &&
                                !string.Equals(s, "To Be Filled By O.E.M.", StringComparison.OrdinalIgnoreCase))
                            {
                                return s;
                            }
                        }
                    }
                }
            }
            catch
            {
                // 忽略 WMI 异常，由上层汇总兜底
            }
            return string.Empty;
        }

        /// <summary>
        /// 校验离线卡密签名、机器码绑定与服务器时间有效期
        /// 格式：XY1.&lt;Base64Url(Payload)&gt;.&lt;Base64Url(Signature)&gt;
        /// Payload 格式：machine|expiry_yyyyMMdd_or_PERM|tier
        /// </summary>
        public static bool VerifyLicenseKey(string key, DateTime serverUtcNow, out string reason)
        {
            reason = string.Empty;
            if (string.IsNullOrWhiteSpace(key))
            {
                reason = "卡密不能为空。";
                return false;
            }

            string normalized = key.Trim();
            string[] parts = normalized.Split('.');
            if (parts.Length != 3 || !string.Equals(parts[0], "XY1", StringComparison.Ordinal))
            {
                reason = "卡密格式无效（应为 XY1.xxx.xxx）。";
                return false;
            }

            byte[] payloadBytes;
            byte[] sigBytes;
            try
            {
                payloadBytes = Base64UrlDecode(parts[1]);
                sigBytes = Base64UrlDecode(parts[2]);
            }
            catch
            {
                reason = "卡密编码损坏，无法解析。";
                return false;
            }

            try
            {
                using (RSACryptoServiceProvider rsa = new RSACryptoServiceProvider())
                {
                    rsa.FromXmlString(RSA_PUBLIC_KEY_XML);
                    bool ok = rsa.VerifyData(payloadBytes, CryptoConfig.MapNameToOID("SHA256"), sigBytes);
                    if (!ok)
                    {
                        reason = "卡密签名校验失败，请确认卡密是否完整或被篡改。";
                        return false;
                    }
                }
            }
            catch
            {
                reason = "RSA 验签过程异常。";
                return false;
            }

            string payload = Encoding.UTF8.GetString(payloadBytes);
            string[] fields = payload.Split('|');
            if (fields.Length < 2)
            {
                reason = "卡密载荷结构无效。";
                return false;
            }

            string targetMachine = fields[0].Trim();
            string expiryRaw = fields[1].Trim().ToUpperInvariant();
            string tier = fields.Length >= 3 ? fields[2].Trim() : "PRO";

            // 1. 校验机器码绑定（* 或 ANY 表示通用卡密）
            if (!string.Equals(targetMachine, "*", StringComparison.Ordinal) &&
                !string.Equals(targetMachine, "ANY", StringComparison.OrdinalIgnoreCase))
            {
                string expected = NormalizeMachineCode(GetMachineCode());
                string actual = NormalizeMachineCode(targetMachine);
                if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "该卡密已绑定其他设备（绑定码：" + targetMachine + "），当前设备不可用。";
                    return false;
                }
            }

            // 2. 校验有效期（采用服务器 HTTP Date 防止篡改本地系统时间）
            string expiryDesc;
            if (string.Equals(expiryRaw, "PERM", StringComparison.Ordinal) ||
                string.Equals(expiryRaw, "99991231", StringComparison.Ordinal))
            {
                expiryDesc = "永久有效";
            }
            else
            {
                DateTime expireDate;
                if (!DateTime.TryParseExact(expiryRaw, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out expireDate))
                {
                    reason = "卡密有效期格式无效。";
                    return false;
                }

                // 按北京时间 (UTC+8) 校验自然日
                DateTime serverCstDate = serverUtcNow.ToUniversalTime().AddHours(8).Date;
                if (serverCstDate > expireDate.Date)
                {
                    reason = string.Format("卡密已于 {0:yyyy-MM-dd} 过期（当前网络校验日期：{1:yyyy-MM-dd}）。",
                        expireDate, serverCstDate);
                    return false;
                }
                expiryDesc = expireDate.ToString("yyyy-MM-dd");
            }

            reason = string.Format("卡密验证通过（授权类型：{0}，有效期：{1}）", tier, expiryDesc);
            return true;
        }

        /// <summary>
        /// 校验管理员授权口令（加盐 SHA-256）
        /// </summary>
        public static bool VerifyAdminPasscode(string passcode)
        {
            if (string.IsNullOrWhiteSpace(passcode))
            {
                return false;
            }

            string salted = ADMIN_SALT + ":" + passcode.Trim();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(salted));
                StringBuilder sb = new StringBuilder(64);
                for (int i = 0; i < hash.Length; i++)
                {
                    sb.Append(hash[i].ToString("x2"));
                }
                string actual = sb.ToString();
                return FixedTimeEquals(actual, ADMIN_HASH);
            }
        }

        private static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length)
            {
                return false;
            }
            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }
            return diff == 0;
        }

        private static string NormalizeMachineCode(string code)
        {
            if (string.IsNullOrEmpty(code)) return string.Empty;
            return code.Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant();
        }

        private static byte[] Base64UrlDecode(string input)
        {
            string s = input.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            return Convert.FromBase64String(s);
        }

        /// <summary>
        /// 检查当前是否已获得本地持久化授权
        /// </summary>
        public static bool TryCheckSavedAuthorization(DateTime serverUtcNow, out string statusText)
        {
            statusText = string.Empty;
            try
            {
                string path = LicenseFilePath;
                if (!File.Exists(path))
                {
                    return false;
                }

                byte[] encrypted = File.ReadAllBytes(path);
                byte[] plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string content = Encoding.UTF8.GetString(plain);

                string[] lines = content.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 2)
                {
                    return false;
                }

                string authType = lines[0].Trim();
                string authValue = lines[1].Trim();

                if (string.Equals(authType, "ADMIN", StringComparison.Ordinal))
                {
                    if (string.Equals(authValue, ADMIN_HASH, StringComparison.Ordinal))
                    {
                        statusText = "已通过管理员永久授权";
                        return true;
                    }
                }
                else if (string.Equals(authType, "KEY", StringComparison.Ordinal))
                {
                    string reason;
                    if (VerifyLicenseKey(authValue, serverUtcNow, out reason))
                    {
                        statusText = reason;
                        return true;
                    }
                    statusText = reason;
                }
            }
            catch
            {
                // 忽略解密失败或损坏，要求重新验证
            }
            return false;
        }

        private static void SaveAuthorization(string authType, string authValue)
        {
            try
            {
                string path = LicenseFilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                string payload = authType + "\n" + authValue + "\n" + DateTime.UtcNow.ToString("o");
                byte[] plain = Encoding.UTF8.GetBytes(payload);
                byte[] encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);
                File.WriteAllBytes(path, encrypted);
            }
            catch
            {
                // 持久化失败不阻断本次更新
            }
        }

        /// <summary>
        /// 清除本地保存的授权记录（可用于测试或切换授权）
        /// </summary>
        public static void ClearSavedAuthorization()
        {
            try
            {
                if (File.Exists(LicenseFilePath))
                {
                    File.Delete(LicenseFilePath);
                }
            }
            catch { }
        }

        /// <summary>
        /// 获取本机授权状态单行摘要（用于在更新弹窗展示）
        /// </summary>
        public static string GetAuthorizationSummary(DateTime serverUtcNow, bool requireLicense, out bool isAuthorized)
        {
            string mc = GetMachineCode();
            if (!requireLicense)
            {
                isAuthorized = true;
                return "授权状态：当前版本免授权 | 机器码：" + mc;
            }

            string reason;
            if (TryCheckSavedAuthorization(serverUtcNow, out reason))
            {
                isAuthorized = true;
                return "授权状态：已授权 | 机器码：" + mc;
            }

            isAuthorized = false;
            return "授权状态：未授权（需卡密或管理员口令） | 机器码：" + mc;
        }

        /// <summary>
        /// 手动打开授权管理弹窗（可用于激活、续期或切换授权）
        /// </summary>
        public static bool ShowManageAuthorizationDialog(IWin32Window owner, DateTime serverUtcNow)
        {
            string savedReason;
            TryCheckSavedAuthorization(serverUtcNow, out savedReason);
            using (UpdateAuthDialog dlg = new UpdateAuthDialog(serverUtcNow, savedReason))
            {
                DialogResult res = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                return res == DialogResult.OK;
            }
        }

        /// <summary>
        /// 在发起远程更新下载前确认用户是否已授权；未授权则弹窗引导输入卡密或管理员口令
        /// </summary>
        public static bool EnsureUpdateAuthorized(IWin32Window owner, DateTime serverUtcNow, bool requireLicense)
        {
            if (!requireLicense)
            {
                return true;
            }

            string savedReason;
            if (TryCheckSavedAuthorization(serverUtcNow, out savedReason))
            {
                return true;
            }

            using (UpdateAuthDialog dlg = new UpdateAuthDialog(serverUtcNow, savedReason))
            {
                DialogResult res = owner != null ? dlg.ShowDialog(owner) : dlg.ShowDialog();
                return res == DialogResult.OK;
            }
        }

        /// <summary>
        /// 远程更新授权弹窗（支持离线卡密激活与管理员口令解锁）
        /// </summary>
        private class UpdateAuthDialog : Form
        {
            private readonly DateTime _serverUtcNow;
            private TextBox _txtMachine;
            private TextBox _txtKey;
            private TextBox _txtAdminPwd;
            private Panel _pnlAdmin;
            private Label _lblHint;
            private Button _btnToggleAdmin;
            private bool _adminExpanded;

            public UpdateAuthDialog(DateTime serverUtcNow, string initialHint)
            {
                _serverUtcNow = serverUtcNow;
                InitializeUi(initialHint);
            }

            private void InitializeUi(string initialHint)
            {
                this.Text = "远程更新授权验证 - XY工具箱";
                this.Size = new Size(490, 340);
                this.StartPosition = FormStartPosition.CenterParent;
                this.FormBorderStyle = FormBorderStyle.FixedDialog;
                this.MaximizeBox = false;
                this.MinimizeBox = false;
                this.BackColor = Color.FromArgb(28, 32, 40);
                this.ForeColor = Color.White;

                Label lblTitle = new Label();
                lblTitle.Text = "此更新需要授权验证，请输入授权卡密或联系管理员获取授权。";
                lblTitle.Location = new Point(22, 18);
                lblTitle.Size = new Size(435, 22);
                lblTitle.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
                lblTitle.ForeColor = Color.FromArgb(110, 190, 255);
                this.Controls.Add(lblTitle);

                // 本机机器码
                Label lblMachine = new Label();
                lblMachine.Text = "本机机器码：";
                lblMachine.Location = new Point(22, 54);
                lblMachine.Size = new Size(92, 24);
                lblMachine.Font = new Font("Microsoft YaHei UI", 9F);
                lblMachine.ForeColor = Color.FromArgb(210, 215, 225);
                this.Controls.Add(lblMachine);

                _txtMachine = new TextBox();
                _txtMachine.Text = GetMachineCode();
                _txtMachine.ReadOnly = true;
                _txtMachine.Location = new Point(116, 51);
                _txtMachine.Size = new Size(220, 25);
                _txtMachine.Font = new Font("Consolas", 10F, FontStyle.Bold);
                _txtMachine.BackColor = Color.FromArgb(38, 44, 56);
                _txtMachine.ForeColor = Color.FromArgb(140, 230, 170);
                _txtMachine.BorderStyle = BorderStyle.FixedSingle;
                this.Controls.Add(_txtMachine);

                Button btnCopy = new Button();
                btnCopy.Text = "复制机器码";
                btnCopy.Location = new Point(346, 50);
                btnCopy.Size = new Size(106, 27);
                btnCopy.BackColor = Color.FromArgb(52, 60, 76);
                btnCopy.ForeColor = Color.White;
                btnCopy.FlatStyle = FlatStyle.Flat;
                btnCopy.FlatAppearance.BorderSize = 0;
                btnCopy.Click += BtnCopy_Click;
                this.Controls.Add(btnCopy);

                // 授权卡密输入
                Label lblKey = new Label();
                lblKey.Text = "授权卡密：";
                lblKey.Location = new Point(22, 92);
                lblKey.Size = new Size(92, 22);
                lblKey.Font = new Font("Microsoft YaHei UI", 9F);
                lblKey.ForeColor = Color.FromArgb(210, 215, 225);
                this.Controls.Add(lblKey);

                _txtKey = new TextBox();
                _txtKey.Location = new Point(22, 118);
                _txtKey.Size = new Size(430, 62);
                _txtKey.Multiline = true;
                _txtKey.ScrollBars = ScrollBars.Vertical;
                _txtKey.Font = new Font("Consolas", 9F);
                _txtKey.BackColor = Color.FromArgb(20, 23, 30);
                _txtKey.ForeColor = Color.White;
                _txtKey.BorderStyle = BorderStyle.FixedSingle;
                this.Controls.Add(_txtKey);

                _lblHint = new Label();
                _lblHint.Text = string.IsNullOrEmpty(initialHint)
                    ? "提示：输入以 XY1. 开头的离线卡密，验证通过后自动记住本机授权。"
                    : initialHint;
                _lblHint.Location = new Point(22, 186);
                _lblHint.Size = new Size(430, 34);
                _lblHint.Font = new Font("Microsoft YaHei UI", 8.5F);
                _lblHint.ForeColor = string.IsNullOrEmpty(initialHint)
                    ? Color.FromArgb(165, 175, 190)
                    : Color.FromArgb(255, 180, 100);
                this.Controls.Add(_lblHint);

                // 管理员口令展开区（默认折叠）
                _pnlAdmin = new Panel();
                _pnlAdmin.Location = new Point(22, 222);
                _pnlAdmin.Size = new Size(430, 44);
                _pnlAdmin.Visible = false;

                Label lblAdmin = new Label();
                lblAdmin.Text = "管理员口令：";
                lblAdmin.Location = new Point(0, 10);
                lblAdmin.Size = new Size(90, 22);
                lblAdmin.Font = new Font("Microsoft YaHei UI", 9F);
                lblAdmin.ForeColor = Color.FromArgb(210, 215, 225);
                _pnlAdmin.Controls.Add(lblAdmin);

                _txtAdminPwd = new TextBox();
                _txtAdminPwd.Location = new Point(94, 7);
                _txtAdminPwd.Size = new Size(224, 25);
                _txtAdminPwd.UseSystemPasswordChar = true;
                _txtAdminPwd.BackColor = Color.FromArgb(20, 23, 30);
                _txtAdminPwd.ForeColor = Color.White;
                _txtAdminPwd.BorderStyle = BorderStyle.FixedSingle;
                _pnlAdmin.Controls.Add(_txtAdminPwd);

                Button btnAdminOk = new Button();
                btnAdminOk.Text = "口令解锁";
                btnAdminOk.Location = new Point(328, 6);
                btnAdminOk.Size = new Size(100, 27);
                btnAdminOk.BackColor = Color.FromArgb(180, 110, 40);
                btnAdminOk.ForeColor = Color.White;
                btnAdminOk.FlatStyle = FlatStyle.Flat;
                btnAdminOk.FlatAppearance.BorderSize = 0;
                btnAdminOk.Click += BtnAdminOk_Click;
                _pnlAdmin.Controls.Add(btnAdminOk);

                this.Controls.Add(_pnlAdmin);

                // 底部按钮栏
                _btnToggleAdmin = new Button();
                _btnToggleAdmin.Text = "管理员口令解锁 ▾";
                _btnToggleAdmin.Location = new Point(22, 248);
                _btnToggleAdmin.Size = new Size(135, 34);
                _btnToggleAdmin.BackColor = Color.FromArgb(44, 50, 62);
                _btnToggleAdmin.ForeColor = Color.FromArgb(210, 215, 225);
                _btnToggleAdmin.FlatStyle = FlatStyle.Flat;
                _btnToggleAdmin.FlatAppearance.BorderSize = 0;
                _btnToggleAdmin.Click += BtnToggleAdmin_Click;
                this.Controls.Add(_btnToggleAdmin);

                Button btnVerifyKey = new Button();
                btnVerifyKey.Text = "验证卡密并更新";
                btnVerifyKey.Location = new Point(236, 248);
                btnVerifyKey.Size = new Size(126, 34);
                btnVerifyKey.BackColor = Color.FromArgb(40, 120, 225);
                btnVerifyKey.ForeColor = Color.White;
                btnVerifyKey.FlatStyle = FlatStyle.Flat;
                btnVerifyKey.FlatAppearance.BorderSize = 0;
                btnVerifyKey.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
                btnVerifyKey.Click += BtnVerifyKey_Click;
                this.Controls.Add(btnVerifyKey);

                Button btnCancel = new Button();
                btnCancel.Text = "取消";
                btnCancel.Location = new Point(372, 248);
                btnCancel.Size = new Size(80, 34);
                btnCancel.BackColor = Color.FromArgb(56, 62, 74);
                btnCancel.ForeColor = Color.White;
                btnCancel.FlatStyle = FlatStyle.Flat;
                btnCancel.FlatAppearance.BorderSize = 0;
                btnCancel.Click += delegate { this.DialogResult = DialogResult.Cancel; this.Close(); };
                this.Controls.Add(btnCancel);

                this.AcceptButton = btnVerifyKey;
                this.CancelButton = btnCancel;
            }

            private void BtnCopy_Click(object sender, EventArgs e)
            {
                try
                {
                    Clipboard.SetText(_txtMachine.Text);
                    _lblHint.ForeColor = Color.FromArgb(130, 220, 160);
                    _lblHint.Text = "已复制本机机器码：" + _txtMachine.Text + "，请发送给管理员签发卡密。";
                }
                catch
                {
                    _lblHint.ForeColor = Color.FromArgb(255, 160, 120);
                    _lblHint.Text = "剪贴板复制失败，请手动选中机器码复制。";
                }
            }

            private void BtnToggleAdmin_Click(object sender, EventArgs e)
            {
                _adminExpanded = !_adminExpanded;
                _pnlAdmin.Visible = _adminExpanded;
                if (_adminExpanded)
                {
                    this.Height = 386;
                    _btnToggleAdmin.Text = "收起管理员口令 ▴";
                    SetBottomButtonsTop(292);
                    _txtAdminPwd.Focus();
                }
                else
                {
                    this.Height = 340;
                    _btnToggleAdmin.Text = "管理员口令解锁 ▾";
                    SetBottomButtonsTop(248);
                }
            }

            private void SetBottomButtonsTop(int top)
            {
                foreach (Control ctrl in this.Controls)
                {
                    if (ctrl is Button && ctrl.Top >= 240)
                    {
                        ctrl.Top = top;
                    }
                }
            }

            private void BtnVerifyKey_Click(object sender, EventArgs e)
            {
                string reason;
                string key = _txtKey.Text.Trim();
                if (VerifyLicenseKey(key, _serverUtcNow, out reason))
                {
                    SaveAuthorization("KEY", key);
                    MessageBox.Show(this, reason + "\n即将开始下载更新包。", "授权成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                }
                else
                {
                    _lblHint.ForeColor = Color.FromArgb(255, 120, 120);
                    _lblHint.Text = reason;
                }
            }

            private void BtnAdminOk_Click(object sender, EventArgs e)
            {
                if (VerifyAdminPasscode(_txtAdminPwd.Text))
                {
                    SaveAuthorization("ADMIN", ADMIN_HASH);
                    MessageBox.Show(this, "管理员口令验证通过，已授权本机更新。", "授权成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    this.DialogResult = DialogResult.OK;
                    this.Close();
                }
                else
                {
                    _lblHint.ForeColor = Color.FromArgb(255, 120, 120);
                    _lblHint.Text = "管理员口令错误，请重试。";
                }
            }
        }
    }
}
