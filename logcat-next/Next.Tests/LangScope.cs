using Next.App.Localization;

namespace Next.Tests;

/// <summary>
/// 本地化断言的语言固定器：同一断言在中文 / 英文界面各跑一遍，
/// 只测一种语言时把被测代码退回硬编码文案仍然全绿，抓不住回归。
/// 作用对象是测试自建的 <see cref="LocalizationService"/> 实例，不触碰全局单例（并行安全）。
/// </summary>
static class LangScope
{
    public static void InZh(LocalizationService service, Action body) =>
        Run(service, LocalizationService.ZhCn, body);

    public static void InEn(LocalizationService service, Action body) =>
        Run(service, LocalizationService.En, body);

    static void Run(LocalizationService service, string lang, Action body)
    {
        service.SetLanguage(lang, save: false);
        try
        {
            body();
        }
        finally
        {
            service.SetLanguage(LocalizationService.ZhCn, save: false);
        }
    }
}
