namespace FTP_Tool.Tests;

public class IconResourceTests
{
    // The tray reads its icon from this embedded resource; the app must ship a real multi-size ICO.
    [Fact]
    public void Embedded_icon_is_a_multi_size_ico()
    {
        using var stream = typeof(FTP_Tool.MainWindow).Assembly.GetManifestResourceStream("icon.ico");
        Assert.NotNull(stream);

        using var buffer = new MemoryStream();
        stream!.CopyTo(buffer);
        var bytes = buffer.ToArray();

        Assert.Equal(new byte[] { 0, 0, 1, 0 }, bytes[..4]);           // ICO header
        int frames = BitConverter.ToUInt16(bytes, 4);
        Assert.True(frames >= 5, $"expected several sizes for sharp small icons, found {frames}");
    }
}
