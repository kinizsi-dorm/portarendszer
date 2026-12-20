namespace Jantar.Driver.Tests;

public class SerialLinkTests
{
    private const string MissingPort = "/dev/jantar-no-such-port";

    [Fact]
    public void Open_of_a_missing_port_throws_a_port_exception()
    {
        using var link = new SerialLink(MissingPort);

        Assert.Throws<JantarPortException>(link.Open);
        Assert.False(link.IsOpen);
    }

    [Fact]
    public void Write_and_read_on_a_closed_port_throw_port_exceptions()
    {
        using var link = new SerialLink(MissingPort);

        Assert.Throws<JantarPortException>(() => link.Write([0xCC]));
        Assert.Throws<JantarPortException>(() => link.ReadByte(TimeSpan.FromMilliseconds(10)));
        Assert.Throws<JantarPortException>(link.DiscardInput);
    }

    [Fact]
    public void Close_of_a_closed_port_does_nothing()
    {
        using var link = new SerialLink(MissingPort);

        link.Close();

        Assert.False(link.IsOpen);
    }
}
