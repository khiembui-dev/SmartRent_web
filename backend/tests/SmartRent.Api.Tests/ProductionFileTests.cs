using SmartRent.Api.Features.Files;

namespace SmartRent.Api.Tests;

public class ProductionFileTests
{
    [Theory]
    [InlineData("demo/room.jpg")]
    [InlineData("demo/signed.pdf")]
    public void OnlyEmptyKnownDemoPlaceholdersUseTheFileId(string key)
    {
        var id = Guid.NewGuid();
        Assert.Equal(id.ToString("N"), TicketFileStore.StorageName(id,key,0));
        Assert.Null(TicketFileStore.StorageName(id,key,100));
    }

    [Theory]
    [InlineData("../appsettings.Production.json")]
    [InlineData("/etc/passwd")]
    [InlineData("demo/../../secret")]
    [InlineData("demo/other.pdf")]
    public void MetadataNeverSelectsAnArbitraryPath(string key) =>
        Assert.Null(TicketFileStore.StorageName(Guid.NewGuid(),key,0));

    [Fact]
    public void NormalUploadsKeepTheirValidatedUuidStorageName()
    {
        var key=Guid.NewGuid().ToString("N");
        Assert.Equal(key,TicketFileStore.StorageName(Guid.NewGuid(),key,2048));
    }
}
