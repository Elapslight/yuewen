using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// First-run defaults. The four seeded sources are the ones the owner asked for;
/// URLs / regexes / content selectors were verified against the live sites
/// (see fixtures/ for the captured pages). Adding a site is just appending a
/// SourceSite — via 设置 → 信息源 or by editing data/sources.json.
/// </summary>
public static class Seed
{
    public static List<SourceSite> DefaultSources() => new()
    {
        new SourceSite
        {
            Id = "gov-cn",
            Name = "中国政府网",
            Category = "国家政策",
            HomeUrl = "https://www.gov.cn/",
            ListUrls = new()
            {
                "https://www.gov.cn/",
                "https://www.gov.cn/zhengce/"
            },
            LinkPattern = @"content_\d+\.htm",
            ContentSelector = "pages_content",
            Enabled = true,
            Builtin = true,
            Accent = "#2F6FEB",
            MaxItemsPerRun = 12
        },
        new SourceSite
        {
            Id = "ndrc",
            Name = "国家发展改革委",
            Category = "部委发布",
            HomeUrl = "https://www.ndrc.gov.cn/",
            ListUrls = new()
            {
                "https://www.ndrc.gov.cn/",
                "https://www.ndrc.gov.cn/xwdt/",
                "https://www.ndrc.gov.cn/xwdt/tzgg/",
                "https://www.ndrc.gov.cn/xxgk/zcfb/fzggwl/",
                "https://www.ndrc.gov.cn/xxgk/zcfb/tz/"
            },
            LinkPattern = @"t\d{8}_\d+\.html",
            ContentSelector = "article_con",
            Enabled = true,
            Builtin = true,
            Accent = "#0E9384",
            MaxItemsPerRun = 14
        },
        new SourceSite
        {
            Id = "ah-gov",
            Name = "安徽省人民政府",
            Category = "地方政务",
            HomeUrl = "https://www.ah.gov.cn/",
            ListUrls = new()
            {
                "https://www.ah.gov.cn/",
                "https://www.ah.gov.cn/zwyw/jryw/index.html",
                "https://www.ah.gov.cn/zwgk/zctc/index.html",
                "https://www.ah.gov.cn/zwyw/zyzz/index.html"
            },
            LinkPattern = @"ah\.gov\.cn/(?:zwyw|zwgk|public|content)/[^""'\s<>]+\.html",
            ContentSelector = "wzcon",
            Enabled = true,
            Builtin = true,
            Accent = "#B45309",
            MaxItemsPerRun = 12
        },
        new SourceSite
        {
            Id = "ah-fzggw",
            Name = "安徽省发展和改革委",
            Category = "地方政务",
            HomeUrl = "https://fzggw.ah.gov.cn/",
            ListUrls = new()
            {
                "https://fzggw.ah.gov.cn/",
                "https://fzggw.ah.gov.cn/ywdt/",
                "https://fzggw.ah.gov.cn/ywdt/gzdt/",
                "https://fzggw.ah.gov.cn/ywdt/fgyw/",
                "https://fzggw.ah.gov.cn/ywdt/tzgg/"
            },
            LinkPattern = @"fzggw\.ah\.gov\.cn/(?:ywdt|public|gzcy)/[^""'\s<>]+\.html",
            ContentSelector = "ls-article-info",
            Enabled = true,
            Builtin = true,
            Accent = "#7C3AED",
            MaxItemsPerRun = 12
        }
    };

    public static List<Keyword> DefaultKeywords() => new()
    {
        new Keyword { Text = "政策", Group = "政策", Weight = 1 },
        new Keyword { Text = "规划", Group = "规划", Weight = 2 },
        new Keyword { Text = "产业", Group = "产业", Weight = 2 },
        new Keyword { Text = "人工智能", Group = "产业", Weight = 3, Aliases = "AI|大模型|智能体" },
        new Keyword { Text = "新质生产力", Group = "产业", Weight = 3 },
        new Keyword { Text = "数据要素", Group = "数据", Weight = 2, Aliases = "数据要素×|公共数据|数据交易" },
        new Keyword { Text = "投资", Group = "经济", Weight = 2, Aliases = "固定资产投资|重大项目|中央预算内" },
        new Keyword { Text = "财政", Group = "经济", Weight = 1, Aliases = "专项债|转移支付|超长期特别国债" },
        new Keyword { Text = "能源", Group = "能源", Weight = 2, Aliases = "新能源|可再生能源|双碳|电力市场|储能" },
        new Keyword { Text = "营商环境", Group = "政务", Weight = 2 },
        new Keyword { Text = "安徽", Group = "地方", Weight = 2, Aliases = "皖" }
    };

    public static AppSettings DefaultSettings() => new()
    {
        ProviderId = "deepseek",
        BaseUrl = "https://api.deepseek.com/v1",
        Model = "deepseek-chat",
        Depth = ThinkingDepth.Standard,
        MaxTokens = 1400,
        Temperature = 0.2
    };

    /// <summary>OpenAI-compatible provider presets; only one request shape is used.</summary>
    public static List<AiProvider> Providers() => new()
    {
        new AiProvider { Id = "deepseek", Name = "DeepSeek", BaseUrl = "https://api.deepseek.com/v1", DefaultModel = "deepseek-chat", Hint = "性价比高，中文概括稳定" },
        new AiProvider { Id = "openai", Name = "OpenAI", BaseUrl = "https://api.openai.com/v1", DefaultModel = "gpt-4o-mini", Hint = "兼容 /chat/completions" },
        new AiProvider { Id = "zhipu", Name = "智谱 GLM", BaseUrl = "https://open.bigmodel.cn/api/paas/v4", DefaultModel = "glm-4-flash", Hint = "glm-4-flash 额度友好" },
        new AiProvider { Id = "moonshot", Name = "月之暗面", BaseUrl = "https://api.moonshot.cn/v1", DefaultModel = "moonshot-v1-8k", Hint = "长文本处理见长" },
        new AiProvider { Id = "dashscope", Name = "通义千问", BaseUrl = "https://dashscope.aliyuncs.com/compatible-mode/v1", DefaultModel = "qwen-plus", Hint = "兼容模式" },
        new AiProvider { Id = "siliconflow", Name = "硅基流动", BaseUrl = "https://api.siliconflow.cn/v1", DefaultModel = "deepseek-ai/DeepSeek-V3", Hint = "聚合多种开源模型" },
        new AiProvider { Id = "ollama", Name = "本地 Ollama", BaseUrl = "http://127.0.0.1:11434/v1", DefaultModel = "qwen2.5:7b", Hint = "本地推理，Key 可留空" },
        new AiProvider { Id = "custom", Name = "自定义接口", BaseUrl = "", DefaultModel = "", Hint = "任何 OpenAI 兼容 /chat/completions" },
    };
}
