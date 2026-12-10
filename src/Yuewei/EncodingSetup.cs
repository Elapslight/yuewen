namespace Yuewei;

/// <summary>.NET Core ships only Unicode + Latin1 by default; the GBK/GB18030 family
/// used by many Chinese government portals needs the code-pages provider.</summary>
public static class EncodingSetup
{
    private static bool _done;

    public static void Init()
    {
        if (_done) return;
        _done = true;
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        }
        catch
        {
            // Without the provider UTF-8 sites still work; GBK pages will fall back.
        }
    }
}
