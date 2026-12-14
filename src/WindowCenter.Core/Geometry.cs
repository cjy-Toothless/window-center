namespace WindowCenter.Core;

/// <summary>一个整数坐标点，单位为物理像素。</summary>
public readonly record struct PointInt(int X, int Y);

/// <summary>
/// 一个整数矩形（左上角坐标与宽高），单位为物理像素。
/// 宽或高不大于 0 表示空矩形。
/// </summary>
public readonly record struct RectInt(int X, int Y, int Width, int Height)
{
    public int Left => X;

    public int Top => Y;

    public int Right => X + Width;

    public int Bottom => Y + Height;

    /// <summary>宽和高都大于 0 时为 true。</summary>
    public bool HasArea => Width > 0 && Height > 0;

    public bool IsEmpty => !HasArea;

    public RectInt Offset(int dx, int dy) => new(X + dx, Y + dy, Width, Height);
}

/// <summary>
/// 一次居中计算的结果。目标位置不改变窗口尺寸，只平移窗口。
/// </summary>
public readonly record struct CenterResult(
    RectInt WorkArea,
    RectInt OuterBounds,
    RectInt VisibleBounds,
    RectInt TargetOuterBounds,
    RectInt TargetVisibleBounds)
{
    /// <summary>SetWindowPos 所需的目标外矩形左上角（物理像素）。</summary>
    public PointInt TargetOuterTopLeft => new(TargetOuterBounds.X, TargetOuterBounds.Y);

    public PointInt TargetVisibleTopLeft => new(TargetVisibleBounds.X, TargetVisibleBounds.Y);

    /// <summary>按 1px 默认容差判断当前位置是否已经满足居中目标。</summary>
    public bool IsAlreadyCentered =>
        CenteringCalculator.IsWithinTolerance(WorkArea, OuterBounds, VisibleBounds);

    /// <summary>当前位置偏离目标超过默认容差时为 true，调用方需要移动窗口。</summary>
    public bool NeedsMove => !IsAlreadyCentered;
}

/// <summary>
/// 纯整数、逐轴独立的窗口居中算法。
/// 可见矩形不大于工作区时居中；大于工作区时保持尺寸并把可见前缘对齐工作区前缘。
/// 外矩形（SetWindowPos 使用的真实窗口矩形）通过“可见矩形相对外矩形的内缩量”换算，
/// 因此不可见边框、阴影等不会影响可见区域的对齐。
/// </summary>
public static class CenteringCalculator
{
    public const int DefaultTolerancePixels = 1;

    /// <summary>
    /// 计算目标外矩形与可见矩形。工作区、外矩形、可见矩形都必须有正面积，否则抛出
    /// <see cref="ArgumentException"/>。结果不改变任何矩形的大小。
    /// </summary>
    public static CenterResult Calculate(RectInt workArea, RectInt outerBounds, RectInt visibleBounds)
    {
        if (!TryCalculateCore(workArea, outerBounds, visibleBounds, out var result, out var error))
        {
            throw new ArgumentException(error);
        }

        return result;
    }

    /// <summary>非异常版本，供批处理快照中的无效矩形直接过滤。</summary>
    public static bool TryCalculate(
        RectInt workArea,
        RectInt outerBounds,
        RectInt visibleBounds,
        out CenterResult result)
    {
        return TryCalculateCore(workArea, outerBounds, visibleBounds, out result, out _);
    }

    /// <summary>
    /// 判断窗口当前位置与目标位置的偏差是否在两轴容差内。默认容差为 1px；
    /// 容差按外矩形目标左上角比较（等价于比较可见矩形偏移后的位置）。
    /// </summary>
    public static bool IsWithinTolerance(
        RectInt workArea,
        RectInt outerBounds,
        RectInt visibleBounds,
        int tolerancePixels = DefaultTolerancePixels)
    {
        if (tolerancePixels < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tolerancePixels), "容差不能为负数。");
        }

        var result = Calculate(workArea, outerBounds, visibleBounds);
        var dx = Math.Abs((long)result.TargetOuterBounds.X - outerBounds.X);
        var dy = Math.Abs((long)result.TargetOuterBounds.Y - outerBounds.Y);
        return dx <= tolerancePixels && dy <= tolerancePixels;
    }

    /// <summary><see cref="IsWithinTolerance"/> 的别名，默认容差 1px。</summary>
    public static bool IsCentered(
        RectInt workArea,
        RectInt outerBounds,
        RectInt visibleBounds,
        int tolerancePixels = DefaultTolerancePixels)
    {
        return IsWithinTolerance(workArea, outerBounds, visibleBounds, tolerancePixels);
    }

    private static bool TryCalculateCore(
        RectInt workArea,
        RectInt outerBounds,
        RectInt visibleBounds,
        out CenterResult result,
        out string error)
    {
        result = default;

        if (!workArea.HasArea)
        {
            error = "工作区必须有正的宽和高。";
            return false;
        }

        if (!outerBounds.HasArea)
        {
            error = "窗口外矩形必须有正的宽和高。";
            return false;
        }

        if (!visibleBounds.HasArea)
        {
            error = "窗口可见矩形必须有正的宽和高。";
            return false;
        }

        long targetVisibleX = TargetAxisStart(workArea.X, workArea.Width, visibleBounds.Width);
        long targetVisibleY = TargetAxisStart(workArea.Y, workArea.Height, visibleBounds.Height);

        // 外左上角 = 目标可见左上角 - (可见左上角 - 外左上角)。
        long targetOuterX = targetVisibleX + ((long)outerBounds.X - visibleBounds.X);
        long targetOuterY = targetVisibleY + ((long)outerBounds.Y - visibleBounds.Y);

        if (targetOuterX < int.MinValue || targetOuterX > int.MaxValue ||
            targetOuterY < int.MinValue || targetOuterY > int.MaxValue ||
            targetVisibleX < int.MinValue || targetVisibleX > int.MaxValue ||
            targetVisibleY < int.MinValue || targetVisibleY > int.MaxValue)
        {
            error = "居中目标坐标超出 32 位整数范围。";
            return false;
        }

        var targetOuter = new RectInt((int)targetOuterX, (int)targetOuterY, outerBounds.Width, outerBounds.Height);
        var targetVisible = new RectInt(
            (int)targetVisibleX,
            (int)targetVisibleY,
            visibleBounds.Width,
            visibleBounds.Height);

        result = new CenterResult(workArea, outerBounds, visibleBounds, targetOuter, targetVisible);
        error = string.Empty;
        return true;
    }

    private static long TargetAxisStart(int workStart, int workSize, int visibleSize)
    {
        long slack = (long)workSize - visibleSize;

        if (slack >= 0)
        {
            // 向下取整：奇数余量时窗口偏向坐标较小的一侧，最多偏差 1px。
            return (long)workStart + slack / 2;
        }

        // 窗口比工作区大：保留尺寸，可见前缘对齐工作区前缘。
        return workStart;
    }
}
