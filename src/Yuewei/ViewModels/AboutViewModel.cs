using Yuewei.Services;

namespace Yuewei.ViewModels;

/// <summary>关于页: product identity and the author signature.</summary>
public sealed class AboutViewModel : ObservableObject
{
    private readonly MainViewModel _root;
    public AboutViewModel(MainViewModel root) => _root = root;

    public AppState App => _root.State;
    public string Author => "Elapslight";
    public string Version => "1.5.0";
    public string BuildDate => "2026-12";
    public string DataDir => _root.State.Store.Root;
    public string Motto => "见微知著，览要知时。";

    public string Intro =>
        "阅微是一个本地优先的信息聚合工作台：按时抓取你关心的信息源，用你自己的 AI 接口把长文压缩成信息卡，" +
        "每天汇成一页简报。所有数据都在本机文件夹里，不经过任何中转服务器。";

    public string Features => """
        · 四个内置信息源（中国政府网 / 国家发改委 / 安徽省人民政府 / 安徽省发改委），可随时新增
        · 按来源、关键词、相关度、分析状态多维度筛选
        · 本地关键词打分 + 可选 AI 预筛，两道过滤把 token 花在值得的条目上
        · 轻量 / 标准 / 深度 三档推理深度
        · 每日定时抓取，错过自动补跑；支持开机自启
        · 每日 20:00 自动生成「当天发布」信息的简报；抓取可按发布日期或时间段限定
        · 手动粘贴文本即时提炼；每日简报 Markdown 预览与导出
        · 模块化布局：专注模式占满窗口、可拖动分栏调整比例、详情/结果可进入阅读模式
        · 信息详情的 AI 结果与正文可上下或左右排列，占比拖动可调并记住
        · 正文与每日简报都支持类 Word 标注：高亮、字色、加粗、字号、提取摘录，标注只保存在本机
        · AI 分析结果（摘要 + 关键要点）也能高亮 / 加粗 / 改字号
        · 每日简报可收藏，历史列表支持「只看收藏」
        · 页头「立即抓取」旁可直接选抓取日期范围（今天 / 最近 N 天 / 自定义）
        · 关闭窗口可收进系统托盘，后台继续抓取
        · 一键导出/导入数据包，整个文件夹拷走即可迁移
        """;

    public string Privacy => "API Key 仅保存在本地 data/settings.json；导出数据包时默认抹除密钥。";
}
