using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace XY_Deepening_Toolbox.WorkflowEngine.Adapters
{
    public class WorkflowAiConfig
    {
        public string Endpoint { get; set; }
        public string ApiKey { get; set; }
        public string LlmModel { get; set; }
        public string VlmModel { get; set; }
        public string ProxyUrl { get; set; }

        public WorkflowAiConfig()
        {
            Endpoint = "https://apihub.agnes-ai.com/v1";
            ApiKey = "";
            LlmModel = "agnes-3.0-flash";
            VlmModel = "agnes-3.0-flash";
            ProxyUrl = "";
        }
    }

    /// <summary>
    /// AI 网关适配器（基于原生 HttpWebRequest + JavaScriptSerializer，零外部依赖）
    /// 默认兼容 Agnes 网关，自动继承 %LOCALAPPDATA%\XY_ReviewTool\llm_config.json，也支持手动覆盖配置
    /// </summary>
    public static class AiGatewayAdapter
    {
        public static string GetConfigPath()
        {
            string dir = XY_Deepening_Toolbox.Commands.GetApplicationDirectory();
            return Path.Combine(dir, "workflow_ai_config.json");
        }

        public static string GetReviewToolConfigPath()
        {
            try
            {
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                return Path.Combine(Path.Combine(localApp, "XY_ReviewTool"), "llm_config.json");
            }
            catch { return ""; }
        }

        public static WorkflowAiConfig LoadFromReviewToolConfig()
        {
            WorkflowAiConfig cfg = new WorkflowAiConfig();
            try
            {
                string p = GetReviewToolConfigPath();
                if (!string.IsNullOrEmpty(p) && File.Exists(p))
                {
                    JavaScriptSerializer jss = new JavaScriptSerializer();
                    Dictionary<string, object> dict = jss.Deserialize<Dictionary<string, object>>(File.ReadAllText(p, Encoding.UTF8));
                    if (dict != null)
                    {
                        if (dict.ContainsKey("base_url") && dict["base_url"] != null)
                            cfg.Endpoint = dict["base_url"].ToString().Trim();
                        if (dict.ContainsKey("api_key") && dict["api_key"] != null)
                            cfg.ApiKey = dict["api_key"].ToString().Trim();
                        if (dict.ContainsKey("model") && dict["model"] != null)
                        {
                            string m = dict["model"].ToString().Trim();
                            if (!string.IsNullOrEmpty(m))
                            {
                                cfg.LlmModel = m;
                                cfg.VlmModel = m;
                            }
                        }
                    }
                }
            }
            catch { }
            return cfg;
        }

        public static WorkflowAiConfig LoadConfig()
        {
            WorkflowAiConfig reviewCfg = LoadFromReviewToolConfig();
            try
            {
                string path = GetConfigPath();
                if (File.Exists(path))
                {
                    JavaScriptSerializer jss = new JavaScriptSerializer();
                    WorkflowAiConfig cfg = jss.Deserialize<WorkflowAiConfig>(File.ReadAllText(path, Encoding.UTF8));
                    if (cfg != null)
                    {
                        if (string.IsNullOrEmpty(cfg.Endpoint)) cfg.Endpoint = reviewCfg.Endpoint;
                        if (string.IsNullOrEmpty(cfg.ApiKey)) cfg.ApiKey = reviewCfg.ApiKey;
                        if (string.IsNullOrEmpty(cfg.LlmModel)) cfg.LlmModel = reviewCfg.LlmModel;
                        if (string.IsNullOrEmpty(cfg.VlmModel)) cfg.VlmModel = reviewCfg.VlmModel;
                        return cfg;
                    }
                }
            }
            catch { }
            return reviewCfg;
        }

        public static string ResolveChatCompletionsUrl(string endpoint)
        {
            string u = (endpoint ?? "").Trim().TrimEnd('/');
            if (string.IsNullOrEmpty(u)) u = "https://apihub.agnes-ai.com/v1";
            if (!u.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            {
                u = u + "/chat/completions";
            }
            return u;
        }

        public static bool TestConnection(WorkflowAiConfig cfg, out string message)
        {
            message = "";
            if (cfg == null || string.IsNullOrEmpty(cfg.ApiKey))
            {
                message = "API Key 为空，请先填写或读取 ReviewTool 配置。";
                return false;
            }
            string err;
            string reply = SendChatCompletion(cfg, cfg.LlmModel, "Reply only: OK", null, out err);
            if (!string.IsNullOrEmpty(reply))
            {
                message = "连接成功！模型响应: " + reply;
                return true;
            }
            message = "连接失败: " + err;
            return false;
        }

        public static void SaveConfig(WorkflowAiConfig cfg)
        {
            if (cfg == null) return;
            try
            {
                JavaScriptSerializer jss = new JavaScriptSerializer();
                File.WriteAllText(GetConfigPath(), jss.Serialize(cfg), Encoding.UTF8);
            }
            catch { }
        }

        public static bool IsConfigured()
        {
            WorkflowAiConfig cfg = LoadConfig();
            return cfg != null && !string.IsNullOrEmpty(cfg.Endpoint) && !string.IsNullOrEmpty(cfg.ApiKey);
        }

        /// <summary>
        /// 调用 LLM 为未命中图层生成 JSON 映射建议 (SourceLayer -> TargetLayer)
        /// </summary>
        public static Dictionary<string, string> RequestLayerMappings(List<string> unmappedLayers, out string errorMsg)
        {
            errorMsg = "";
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (unmappedLayers == null || unmappedLayers.Count == 0) return result;

            WorkflowAiConfig cfg = LoadConfig();
            if (string.IsNullOrEmpty(cfg.ApiKey))
            {
                errorMsg = "未配置 AI API Key（请先在工作台设置 workflow_ai_config.json）。";
                return result;
            }

            JavaScriptSerializer jss = new JavaScriptSerializer();
            string prompt = "你是建筑/室内施工图 CAD 图层规范专家。请把下列未知图层名映射为标准目标图层（如 A-WALL, A-DOOR, A-WINDOW, S-COL, I-FURN, I-ELEC, I-LIGHT, I-DIM, I-TEXT），仅输出纯 JSON 对象（键为原图层名，值为建议标准图层名），不要输出 markdown 代码块或额外解释。\n图层列表：" +
                jss.Serialize(unmappedLayers);

            string reply = SendChatCompletion(cfg, cfg.LlmModel, prompt, null, out errorMsg);
            if (string.IsNullOrEmpty(reply)) return result;

            try
            {
                string cleanJson = StripMarkdownCodeFence(reply);
                Dictionary<string, object> parsed = jss.Deserialize<Dictionary<string, object>>(cleanJson);
                if (parsed != null)
                {
                    foreach (KeyValuePair<string, object> kv in parsed)
                    {
                        if (!string.IsNullOrEmpty(kv.Key) && kv.Value != null)
                        {
                            result[kv.Key] = kv.Value.ToString().Trim();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                errorMsg = "解析 AI 图层映射响应失败: " + ex.Message;
            }
            return result;
        }

        /// <summary>
        /// 调用 LLM 根据自然语言指令修改或生成工作流步骤 JSON
        /// </summary>
        public static string RequestWorkflowEditJson(string currentWorkflowJson, string userInstruction, out string errorMsg)
        {
            errorMsg = "";
            WorkflowAiConfig cfg = LoadConfig();
            if (string.IsNullOrEmpty(cfg.ApiKey))
            {
                errorMsg = "未配置 AI API Key。";
                return null;
            }

            string prompt = "你是 AutoCAD 翻图工作流编排器。请根据用户需求修改下面的 WorkflowPipeline JSON，保持 StepType 枚举值（0=XrefConvert, 1=SmartMirrorGlobal, 2=SmartMirrorLocalRooms, 3=TopologyMatch, 4=LayoutSync, 5=RuleAudit）不变，只返回修改后的纯 JSON。\n" +
                "用户需求：" + userInstruction + "\n当前 JSON：" + currentWorkflowJson;

            string reply = SendChatCompletion(cfg, cfg.LlmModel, prompt, null, out errorMsg);
            return string.IsNullOrEmpty(reply) ? null : StripMarkdownCodeFence(reply);
        }

        /// <summary>
        /// 调用 VLM 对碰撞冲突局部截图返回结构化尺寸微调建议
        /// </summary>
        public static string RequestVlmCollisionAdvice(byte[] pngBytes, string issueSummary, out string errorMsg)
        {
            errorMsg = "";
            WorkflowAiConfig cfg = LoadConfig();
            if (string.IsNullOrEmpty(cfg.ApiKey))
            {
                errorMsg = "未配置 AI API Key。";
                return "";
            }
            string model = string.IsNullOrEmpty(cfg.VlmModel) ? cfg.LlmModel : cfg.VlmModel;
            string prompt = "你是施工图深化审图专家。以下是局部碰撞冲突区域描述与图纸截图，请给出简明可执行的避让/偏移建议（例如建议移动方向与毫米距离或更换规格）：\n" + issueSummary;
            return SendChatCompletion(cfg, model, prompt, pngBytes, out errorMsg);
        }

        /// <summary>
        /// 截取当前 CAD 绘图区局部图（最大 1024x1024）供 VLM 诊断；无界面环境返回 null
        /// </summary>
        public static byte[] CaptureActiveViewPng(Document doc, int maxSize)
        {
            if (doc == null || doc.Window == null) return null;
            try
            {
                System.Windows.Rect rect = System.Windows.Rect.Empty;
                IntPtr hWnd = doc.Window.Handle;
                if (hWnd == IntPtr.Zero) return null;

                using (Bitmap raw = new Bitmap(maxSize, maxSize))
                {
                    using (Graphics g = Graphics.FromImage(raw))
                    {
                        g.CopyFromScreen(0, 0, 0, 0, new Size(maxSize, maxSize));
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        raw.Save(ms, ImageFormat.Png);
                        return ms.ToArray();
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        private static string SendChatCompletion(WorkflowAiConfig cfg, string model, string prompt, byte[] pngBytes, out string errorMsg)
        {
            errorMsg = "";
            try
            {
                ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072;

                List<object> contentParts = new List<object>();
                contentParts.Add(new Dictionary<string, object>
                {
                    { "type", "text" },
                    { "text", prompt }
                });

                if (pngBytes != null && pngBytes.Length > 0)
                {
                    string b64 = Convert.ToBase64String(pngBytes);
                    contentParts.Add(new Dictionary<string, object>
                    {
                        { "type", "image_url" },
                        { "image_url", new Dictionary<string, object> { { "url", "data:image/png;base64," + b64 } } }
                    });
                }

                Dictionary<string, object> body = new Dictionary<string, object>
                {
                    { "model", string.IsNullOrEmpty(model) ? "gpt-4o-mini" : model },
                    { "temperature", 0.1 },
                    { "messages", new object[] {
                        new Dictionary<string, object> {
                            { "role", "user" },
                            { "content", pngBytes != null && pngBytes.Length > 0 ? (object)contentParts : (object)prompt }
                        }
                    }}
                };

                JavaScriptSerializer jss = new JavaScriptSerializer();
                string json = jss.Serialize(body);
                byte[] bytes = Encoding.UTF8.GetBytes(json);

                string targetUrl = ResolveChatCompletionsUrl(cfg.Endpoint);
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(targetUrl);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = 25000;
                req.ReadWriteTimeout = 25000;
                req.Headers["Authorization"] = "Bearer " + cfg.ApiKey;
                if (!string.IsNullOrEmpty(cfg.ProxyUrl))
                {
                    req.Proxy = new WebProxy(cfg.ProxyUrl);
                }

                req.ContentLength = bytes.Length;
                using (Stream reqStream = req.GetRequestStream())
                {
                    reqStream.Write(bytes, 0, bytes.Length);
                }

                string respText;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                {
                    respText = sr.ReadToEnd();
                }

                Dictionary<string, object> root = jss.Deserialize<Dictionary<string, object>>(respText);
                if (root != null && root.ContainsKey("choices"))
                {
                    System.Collections.IList choices = root["choices"] as System.Collections.IList;
                    if (choices != null && choices.Count > 0)
                    {
                        System.Collections.IDictionary first = choices[0] as System.Collections.IDictionary;
                        if (first != null && first.Contains("message"))
                        {
                            System.Collections.IDictionary msg = first["message"] as System.Collections.IDictionary;
                            if (msg != null && msg.Contains("content") && msg["content"] != null)
                            {
                                return msg["content"].ToString().Trim();
                            }
                        }
                    }
                }
                errorMsg = "AI 返回结果格式为空。";
                return "";
            }
            catch (Exception ex)
            {
                errorMsg = ex.Message;
                return "";
            }
        }

        private static string StripMarkdownCodeFence(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string s = text.Trim();
            if (s.StartsWith("```"))
            {
                int firstNl = s.IndexOf('\n');
                if (firstNl >= 0) s = s.Substring(firstNl + 1);
                int lastFence = s.LastIndexOf("```");
                if (lastFence >= 0) s = s.Substring(0, lastFence);
            }
            return s.Trim();
        }
    }
}
