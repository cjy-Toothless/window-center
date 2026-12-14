namespace WindowCenter.Probe;

/// <summary>探针自己的整数物理像素矩形（独立于被测服务）。</summary>
internal readonly record struct RectI(int X, int Y, int Width, int Height)
{
    public int Left => X;

    public int Top => Y;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool HasArea => Width > 0 && Height > 0;

    public Dictionary<string, object?> ToJson() => new()
    {
        ["x"] = X,
        ["y"] = Y,
        ["width"] = Width,
        ["height"] = Height,
        ["left"] = Left,
        ["top"] = Top,
        ["right"] = Right,
        ["bottom"] = Bottom,
        ["centerX2"] = 2L * X + Width,
        ["centerY2"] = 2L * Y + Height,
    };
}

internal readonly record struct ExpectedGeometry(RectI TargetOuter, RectI TargetVisible)
{
    public Dictionary<string, object?> ToJsonDictionary() => new()
    {
        ["targetOuterBounds"] = TargetOuter.ToJson(),
        ["targetVisibleBounds"] = TargetVisible.ToJson(),
    };
}

/// <summary>
/// 探针独立的期望几何计算：按“可见矩形相对工作区”逐轴求解，不调用 Core 的 CenteringCalculator。
/// 可见尺寸不大于工作区时居中（余量向下取整）；大于工作区时保持尺寸并把可见前缘对齐工作区前缘。
/// 外矩形目标 = 可见目标 +（原外矩形 - 原可见矩形）的内缩量。所有数值均为物理像素整数。
/// </summary>
internal static class ProbeGeometry
{
    public static ExpectedGeometry ComputeExpected(RectI work, RectI outer, RectI visible)
    {
        var targetVisibleLeft = TargetAxisStart(work.X, work.Width, visible.Width);
        var targetVisibleTop = TargetAxisStart(work.Y, work.Height, visible.Height);
        var targetOuterLeft = targetVisibleLeft + ((long)outer.X - visible.X);
        var targetOuterTop = targetVisibleTop + ((long)outer.Y - visible.Y);

        return new ExpectedGeometry(
            new RectI((int)targetOuterLeft, (int)targetOuterTop, outer.Width, outer.Height),
            new RectI((int)targetVisibleLeft, (int)targetVisibleTop, visible.Width, visible.Height));
    }

    private static long TargetAxisStart(int workStart, int workSize, int visibleSize)
    {
        var slack = (long)workSize - visibleSize;
        return slack >= 0 ? workStart + slack / 2 : workStart;
    }

    /// <summary>当前位置相对期望位置的有符号偏差；判断居中时使用可见矩形偏差。</summary>
    public static GeometryDeviation MeasureDeviation(RectI work, RectI outer, RectI visible)
    {
        return MeasureAgainst(work, outer, visible, outer, visible);
    }

    /// <summary>
    /// 以“运动前”的外/可见矩形（尺寸与内缩量）计算独立期望，再与“运动后”的实际矩形比较。
    /// </summary>
    public static GeometryDeviation MeasureAgainst(
        RectI work,
        RectI beforeOuter,
        RectI beforeVisible,
        RectI afterOuter,
        RectI afterVisible)
    {
        var expected = ComputeExpected(work, beforeOuter, beforeVisible);
        var visibleDx = afterVisible.X - expected.TargetVisible.X;
        var visibleDy = afterVisible.Y - expected.TargetVisible.Y;
        var outerDx = afterOuter.X - expected.TargetOuter.X;
        var outerDy = afterOuter.Y - expected.TargetOuter.Y;
        var centerDelta2X = 2L * afterVisible.X + afterVisible.Width - (2L * work.X + work.Width);
        var centerDelta2Y = 2L * afterVisible.Y + afterVisible.Height - (2L * work.Y + work.Height);

        return new GeometryDeviation(
            expected,
            visibleDx,
            visibleDy,
            outerDx,
            outerDy,
            centerDelta2X,
            centerDelta2Y,
            Math.Abs(visibleDx) <= 1 && Math.Abs(visibleDy) <= 1);
    }

    public static int ChooseWindowWidth(RectI work) =>
        Math.Min(640, Math.Max(120, (int)(work.Width * 0.55)));

    public static int ChooseWindowHeight(RectI work) =>
        Math.Min(420, Math.Max(100, (int)(work.Height * 0.50)));

    /// <summary>在工作区内挑一个离中心很远但完整可见的位置（near=true 靠左上，false 靠右下）。</summary>
    public static RectI PickOffCenter(RectI work, int width, int height, bool nearTopLeft)
    {
        var availableX = Math.Max(0, work.Width - width);
        var availableY = Math.Max(0, work.Height - height);
        var insetX = availableX / 10;
        var insetY = availableY / 10;
        var x = nearTopLeft ? work.X + insetX : work.X + availableX - insetX;
        var y = nearTopLeft ? work.Y + insetY : work.Y + availableY - insetY;
        return new RectI(x, y, width, height);
    }
}

internal readonly record struct GeometryDeviation(
    ExpectedGeometry Expected,
    int VisibleDx,
    int VisibleDy,
    int OuterDx,
    int OuterDy,
    long CenterDelta2X,
    long CenterDelta2Y,
    bool Centered)
{
    public Dictionary<string, object?> ToJson() => new()
    {
        ["expectedTargetOuter"] = Expected.TargetOuter.ToJson(),
        ["expectedTargetVisible"] = Expected.TargetVisible.ToJson(),
        ["visibleDx"] = VisibleDx,
        ["visibleDy"] = VisibleDy,
        ["outerDx"] = OuterDx,
        ["outerDy"] = OuterDy,
        ["visibleCenterOffsetX2"] = CenterDelta2X,
        ["visibleCenterOffsetY2"] = CenterDelta2Y,
        ["centeredWithin1px"] = Centered,
    };
}
