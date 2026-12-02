using LopHoc.Common;
using Xunit;

public class BroadcastGovernorTests
{
    static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Starts_at_configured_quality()
    {
        var g = new BroadcastGovernor();
        Assert.Equal(0, g.Level);
        Assert.Equal((1024, 45), g.Apply(1024, 45));
    }

    [Fact]
    public void Sustained_congestion_lowers_quality_step_by_step()
    {
        var g = new BroadcastGovernor();
        Assert.Equal(0, g.Update(30, 32, T0));
        Assert.Equal(0, g.Update(30, 32, T0.AddSeconds(1)));
        Assert.Equal(1, g.Update(30, 32, T0.AddSeconds(2)));
        Assert.Equal(1, g.Update(30, 32, T0.AddSeconds(3)));
        Assert.Equal(2, g.Update(30, 32, T0.AddSeconds(4)));
        Assert.Equal(3, g.Update(30, 32, T0.AddSeconds(6)));
        Assert.Equal(3, g.Update(30, 32, T0.AddSeconds(60))); // không vượt bậc tối đa
    }

    [Fact]
    public void A_few_slow_machines_do_not_lower_quality_for_the_class()
    {
        var g = new BroadcastGovernor();
        for (var i = 0; i < 100; i++) g.Update(5, 32, T0.AddSeconds(i));
        Assert.Equal(0, g.Level);
    }

    [Fact]
    public void Brief_congestion_is_ignored()
    {
        var g = new BroadcastGovernor();
        g.Update(30, 32, T0);
        g.Update(0, 32, T0.AddMilliseconds(500));
        g.Update(30, 32, T0.AddSeconds(1));
        g.Update(0, 32, T0.AddMilliseconds(1500));
        Assert.Equal(0, g.Level);
    }

    [Fact]
    public void Quality_recovers_only_after_a_long_clear_period()
    {
        var g = new BroadcastGovernor();
        g.Update(30, 32, T0); g.Update(30, 32, T0.AddSeconds(2)); g.Update(30, 32, T0.AddSeconds(4));
        Assert.Equal(2, g.Level);
        var t = T0.AddSeconds(5);
        Assert.Equal(2, g.Update(0, 32, t));
        Assert.Equal(2, g.Update(0, 32, t.AddSeconds(19)));
        Assert.Equal(1, g.Update(0, 32, t.AddSeconds(20)));
        Assert.Equal(1, g.Update(0, 32, t.AddSeconds(39)));
        Assert.Equal(0, g.Update(0, 32, t.AddSeconds(40)));
    }

    [Fact]
    public void Middle_zone_holds_level_and_resets_timers()
    {
        var g = new BroadcastGovernor();
        g.Update(30, 32, T0); g.Update(30, 32, T0.AddSeconds(2));
        Assert.Equal(1, g.Level);
        g.Update(0, 32, T0.AddSeconds(3));
        g.Update(10, 32, T0.AddSeconds(15)); // 31% - vùng giữa: xóa bộ đếm "rảnh"
        Assert.Equal(1, g.Update(0, 32, T0.AddSeconds(30)));
    }

    [Fact]
    public void Apply_scales_width_and_quality_with_floors()
    {
        var g = new BroadcastGovernor();
        for (var i = 0; i < 20; i += 2) g.Update(32, 32, T0.AddSeconds(i));
        Assert.Equal(BroadcastGovernor.MaxLevel, g.Level);
        var (w, q) = g.Apply(1024, 45);
        Assert.Equal(640, w); // 1024 x 0,55 = 563 nhưng sàn là 640
        Assert.Equal(27, q);
        var (w2, q2) = g.Apply(800, 30);
        Assert.True(w2 >= BroadcastGovernor.MinWidth);
        Assert.True(q2 >= BroadcastGovernor.MinQuality);
        // Cấu hình vốn thấp hơn sàn thì giữ nguyên, không bị nâng lên.
        Assert.Equal((500, 20), g.Apply(500, 20));
    }

    [Fact]
    public void No_students_keeps_level_and_never_throws()
    {
        var g = new BroadcastGovernor();
        Assert.Equal(0, g.Update(0, 0, T0));
    }
}
