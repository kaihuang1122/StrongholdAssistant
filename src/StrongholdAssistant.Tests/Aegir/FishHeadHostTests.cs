using ASPAssistant.Core.Services;
using Moq;
using StrongholdAssistant.Host;

namespace StrongholdAssistant.Tests;

public sealed class FishHeadHostTests
{
    [Fact]
    public async Task PickedMap_OverridesTheBoardForThisMatchOnly()
    {
        // 2026-12-08 实测：游戏更新后棋盘识别对不上时，玩家在鱼头卡片选地图；选的地图只用在这一局。
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var data = Path.Combine(AppContext.BaseDirectory, "data");
            var api = await HostApi.CreateAsync(data, directory);
            var ocr = new Mock<IOcrEngine>();
            ocr.Setup(o => o.RecognizeRegionAsync(It.IsAny<byte[]>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>()))
                .ReturnsAsync(Array.Empty<OcrTextResult>());
            api.CreateShopReader(ocr.Object);
            api.InitializeField(data, ocr.Object);
            var frame = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "field-411-m06-duplicates.png"));
            var field = await api.RecognizeFieldFrameAsync(frame, DateTimeOffset.UnixEpoch, new(7, null, null, null, true), true, true, []);
            Assert.Equal("m06", field.MapId);

            var auto = await api.ComputeFishHeadAsync(false);
            Assert.Equal("m06", auto!.MapId);
            Assert.False(auto.MapPicked);

            var picked = await api.ComputeFishHeadAsync(false, "m01");
            Assert.Equal("m01", picked!.MapId);
            Assert.True(picked.MapPicked);
            Assert.Equal("m01", (await api.ComputeFishHeadAsync(false))!.MapId);   // 不传就沿用这一局选的
            await Assert.ThrowsAsync<ArgumentException>(() => api.ComputeFishHeadAsync(false, "m99"));

            var back = await api.ComputeFishHeadAsync(false, "");
            Assert.Equal("m06", back!.MapId);
            Assert.False(back.MapPicked);

            await api.ComputeFishHeadAsync(false, "m01");
            await api.ResetMatchAsync();
            Assert.Null(api.PickedFishMap);
        }
        finally { Directory.Delete(directory, true); }
    }
}
