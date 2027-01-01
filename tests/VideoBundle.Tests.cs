using System.Reflection;
using System.Text.Json;
using VideoBundle;
using Xunit;

namespace VideoBundle.Tests;

public sealed class CoreTests
{
    [Fact]
    public void ShortLinkRecognitionIsDeterministic()
    {
        Assert.True(BilibiliUrl.IsShortLink("https://b23.tv/abc"));
        Assert.False(BilibiliUrl.IsShortLink("https://example.org/BV1abcdefghij"));
    }

    [Fact]
    public void StratifyHonorsBudgetAndStableOrder()
    {
        var all = Enumerable.Range(0, 20).Select(i => new BundleBuilder.Scored { t = i, score = 20 - i }).ToList();
        var a = BundleBuilder.Stratify(all, 5, 20);
        var b = BundleBuilder.Stratify(all, 5, 20);
        Assert.Equal(5, a.Count);
        Assert.Equal(a.Select(x => x.t), b.Select(x => x.t));
        Assert.Equal(a.Select(x => x.t).OrderBy(x => x), a.Select(x => x.t));
    }

    [Fact]
    public void AutoBudgetIsBounded()
    {
        Assert.Equal(BundleBuilder.MinAutoFrames, BundleBuilder.AutoBudget(0));
        Assert.InRange(BundleBuilder.AutoBudget(100000), BundleBuilder.MinAutoFrames, BundleBuilder.MaxAutoFrames);
    }

    [Fact]
    public void SettingsProtectsSecretsAndReadsLegacyPlaintext()
    {
        var path = Path.Combine(Path.GetTempPath(), "vb-settings-" + Guid.NewGuid() + ".json");
        try
        {
            var s = SettingsStore.CreateDefault(); s.Cookie = "SESSDATA=secret-value"; s.Token = "token-value";
            SettingsStore.Save(s, path);
            var raw = File.ReadAllText(path);
            Assert.DoesNotContain("secret-value", raw); Assert.DoesNotContain("token-value", raw);
            Assert.Equal(s.Cookie, SettingsStore.Load(path).Cookie);
            File.WriteAllText(path, "{\"Cookie\":\"legacy-cookie\"}");
            Assert.Equal("legacy-cookie", SettingsStore.Load(path).Cookie);
            File.WriteAllText(path, "{\"Cookie\":\"dpapi:not-valid\"}");
            Assert.Equal("", SettingsStore.Load(path).Cookie);
            Assert.Contains("无法解密", SettingsStore.LastError);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    [Fact]
    public void ReplicaGuideStatesExternalAiBoundary()
    {
        var method = typeof(BundleBuilder).GetMethod("BuildReplicaGuide", BindingFlags.NonPublic | BindingFlags.Static)!;
        var text = (string)method.Invoke(null, new object?[] { "BV1234567890", "X", null, 1, 1, 1 })!;
        Assert.Contains("不调用模型", text); Assert.Contains("不自动执行", text); Assert.Contains("不验证复刻结果", text);
    }
}
