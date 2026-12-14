using WindowCenter.Core;

namespace WindowCenter.Tests;

public class CenteringCalculatorTests
{
    [Fact]
    public void Calculate_EvenSlack_CentersEachAxis()
    {
        var work = new RectInt(0, 0, 1000, 800);
        var outer = new RectInt(100, 100, 400, 300);

        var result = CenteringCalculator.Calculate(work, outer, outer);

        Assert.Equal(new RectInt(300, 250, 400, 300), result.TargetOuterBounds);
        Assert.Equal(result.TargetOuterBounds, result.TargetVisibleBounds);
        Assert.Equal(new PointInt(300, 250), result.TargetOuterTopLeft);
        Assert.Equal(new PointInt(300, 250), result.TargetVisibleTopLeft);
        Assert.Equal(work, result.WorkArea);
        Assert.Equal(outer, result.OuterBounds);
        Assert.Equal(outer, result.VisibleBounds);
        Assert.False(result.IsAlreadyCentered);
        Assert.True(result.NeedsMove);
    }

    [Fact]
    public void Calculate_OddSlack_RoundsTowardLeadingEdge_WithAtMostOnePixelBias()
    {
        var work = new RectInt(0, 0, 101, 51);
        var outer = new RectInt(10, 10, 50, 50);

        var result = CenteringCalculator.Calculate(work, outer, outer);

        Assert.Equal(new RectInt(25, 0, 50, 50), result.TargetOuterBounds);
        Assert.Equal(25, result.TargetOuterBounds.Left);
        Assert.Equal(26, work.Right - result.TargetOuterBounds.Right);
        Assert.Equal(0, result.TargetOuterBounds.Top);
        Assert.Equal(1, work.Bottom - result.TargetOuterBounds.Bottom);
        Assert.True(Math.Abs((work.Right - result.TargetOuterBounds.Right) -
                             (result.TargetOuterBounds.Left - work.Left)) <= 1);
        Assert.True(Math.Abs((work.Bottom - result.TargetOuterBounds.Bottom) -
                             (result.TargetOuterBounds.Top - work.Top)) <= 1);
    }

    [Fact]
    public void Calculate_NegativeOddWorkspace_RoundsTowardSmallerCoordinates()
    {
        var work = new RectInt(-101, -51, 101, 51);
        var outer = new RectInt(0, 0, 50, 50);

        var result = CenteringCalculator.Calculate(work, outer, outer);

        Assert.Equal(new RectInt(-76, -51, 50, 50), result.TargetOuterBounds);
        Assert.Equal(25, result.TargetOuterBounds.Left - work.Left);
        Assert.Equal(26, work.Right - result.TargetOuterBounds.Right);
        Assert.Equal(0, result.TargetOuterBounds.Top - work.Top);
        Assert.Equal(1, work.Bottom - result.TargetOuterBounds.Bottom);
    }

    [Fact]
    public void Calculate_NegativeCoordinates_OnSecondaryMonitor()
    {
        var work = new RectInt(-1920, -200, 1920, 1080);
        var outer = new RectInt(-1400, 100, 800, 600);

        var result = CenteringCalculator.Calculate(work, outer, outer);

        Assert.Equal(new RectInt(-1360, 40, 800, 600), result.TargetOuterBounds);
        Assert.False(result.IsAlreadyCentered);
        Assert.True(result.NeedsMove);
        Assert.True(CenteringCalculator.IsCentered(work, result.TargetOuterBounds, result.TargetOuterBounds));
    }

    [Fact]
    public void OversizedWidth_AlignsVisibleLeadingEdgeToWorkArea_AndCentersHeight()
    {
        var work = new RectInt(100, 50, 800, 600);
        var outer = new RectInt(82, 92, 1016, 416);
        var visible = new RectInt(90, 100, 1000, 400);

        var result = CenteringCalculator.Calculate(work, outer, visible);

        // 宽 1000 > 800：保留尺寸，可见左边对齐工作区左边 100。
        // 高 400 <= 600：余量 200，居中到 150。
        Assert.Equal(new RectInt(100, 150, 1000, 400), result.TargetVisibleBounds);
        Assert.Equal(new RectInt(92, 142, 1016, 416), result.TargetOuterBounds);
        Assert.Equal(work.Left, result.TargetVisibleBounds.Left);
        Assert.True(result.TargetVisibleBounds.Right > work.Right);
        Assert.Equal(outer.Width, result.TargetOuterBounds.Width);
        Assert.Equal(outer.Height, result.TargetOuterBounds.Height);
        Assert.False(result.IsAlreadyCentered);
        Assert.True(result.NeedsMove);
    }

    [Fact]
    public void OversizedHeight_AlignsVisibleTopToWorkArea_AndCentersWidth()
    {
        var work = new RectInt(-500, -400, 1000, 700);
        var outer = new RectInt(-490, -460, 620, 920);
        var visible = new RectInt(-480, -450, 600, 900);

        var result = CenteringCalculator.Calculate(work, outer, visible);

        // 高 900 > 700：可见上边对齐工作区上边 -400。
        // 宽 600 <= 1000：余量 400，左边居中到 -300。
        Assert.Equal(new RectInt(-300, -400, 600, 900), result.TargetVisibleBounds);
        Assert.Equal(new RectInt(-310, -410, 620, 920), result.TargetOuterBounds);
        Assert.Equal(work.Top, result.TargetVisibleBounds.Top);
        Assert.True(result.TargetVisibleBounds.Bottom > work.Bottom);
        Assert.Equal(outer.Width, result.TargetOuterBounds.Width);
        Assert.Equal(outer.Height, result.TargetOuterBounds.Height);
    }

    [Fact]
    public void OversizedOnBothAxes_AlignsBothLeadingEdges_AndPreservesOuterSize()
    {
        var work = new RectInt(0, 0, 800, 600);
        var visible = new RectInt(120, 130, 900, 700);
        var actualOuter = new RectInt(110, 120, 920, 720);
        var targetOuter = new RectInt(-10, -10, 920, 720);

        var result = CenteringCalculator.Calculate(work, actualOuter, visible);

        Assert.Equal(new RectInt(0, 0, 900, 700), result.TargetVisibleBounds);
        Assert.Equal(targetOuter, result.TargetOuterBounds);
        Assert.False(result.IsAlreadyCentered);

        var alreadyAligned = CenteringCalculator.Calculate(work, targetOuter, new RectInt(0, 0, 900, 700));
        Assert.True(alreadyAligned.IsAlreadyCentered);
        Assert.False(alreadyAligned.NeedsMove);
        Assert.Equal(targetOuter, alreadyAligned.TargetOuterBounds);
    }

    [Fact]
    public void InvisibleBorders_AreRemovedUsingVisibleMinusOuterOffset()
    {
        var work = new RectInt(0, 0, 1000, 1000);
        var outer = new RectInt(50, 60, 500, 400);
        var visible = new RectInt(63, 91, 477, 361);

        var result = CenteringCalculator.Calculate(work, outer, visible);

        // 目标可见左上角 = ((1000-477)/2, (1000-361)/2) = (261, 319)。
        // 外左上角偏移 = 外 - 可见 = (-13, -31)，故外左上角 = (248, 288)。
        Assert.Equal(new RectInt(261, 319, 477, 361), result.TargetVisibleBounds);
        Assert.Equal(new RectInt(248, 288, 500, 400), result.TargetOuterBounds);
        Assert.Equal(new PointInt(248, 288), result.TargetOuterTopLeft);
        Assert.Equal(new PointInt(261, 319), result.TargetVisibleTopLeft);
        Assert.NotEqual(result.TargetOuterBounds.X, result.TargetVisibleBounds.X);
        Assert.NotEqual(result.TargetOuterBounds.Y, result.TargetVisibleBounds.Y);
    }

    [Fact]
    public void InvisibleBorders_WithEqualVisibleSize_KeepOffsetWhenWindowIsAlreadyCentered()
    {
        var work = new RectInt(0, 0, 1000, 900);
        var outer = new RectInt(40, 50, 520, 420);
        var visible = new RectInt(50, 70, 500, 400);

        var result = CenteringCalculator.Calculate(work, outer, visible);

        // 可见目标 = (250, 250)，外目标 = (240, 230)。
        Assert.Equal(new RectInt(250, 250, 500, 400), result.TargetVisibleBounds);
        Assert.Equal(new RectInt(240, 230, 520, 420), result.TargetOuterBounds);
        Assert.False(result.IsAlreadyCentered);
        Assert.True(result.NeedsMove);
    }

    [Fact]
    public void IsWithinTolerance_DefaultOnePixel_IsAppliedPerAxis()
    {
        var work = new RectInt(0, 0, 1000, 800);

        // 目标外左上角 (250, 200)。
        foreach (var x in new[] { 249, 250, 251 })
        {
            var rect = new RectInt(x, 200, 500, 400);
            Assert.True(CenteringCalculator.IsWithinTolerance(work, rect, rect));
        }

        foreach (var x in new[] { 248, 252 })
        {
            var rect = new RectInt(x, 200, 500, 400);
            Assert.False(CenteringCalculator.IsWithinTolerance(work, rect, rect));
        }

        foreach (var y in new[] { 199, 200, 201 })
        {
            var rect = new RectInt(250, y, 500, 400);
            Assert.True(CenteringCalculator.IsCentered(work, rect, rect));
        }

        foreach (var y in new[] { 198, 202 })
        {
            var rect = new RectInt(250, y, 500, 400);
            Assert.False(CenteringCalculator.IsCentered(work, rect, rect));
        }
    }

    [Fact]
    public void IsWithinTolerance_ZeroAndCustomTolerance()
    {
        var work = new RectInt(0, 0, 1000, 800);
        var actual = new RectInt(252, 202, 500, 400);

        Assert.False(CenteringCalculator.IsWithinTolerance(work, actual, actual));
        Assert.True(CenteringCalculator.IsWithinTolerance(work, actual, actual, 2));
        Assert.False(CenteringCalculator.IsWithinTolerance(work, actual, actual, 1));

        var onePixelOff = new RectInt(251, 200, 500, 400);
        Assert.False(CenteringCalculator.IsWithinTolerance(work, onePixelOff, onePixelOff, 0));
        var exact = new RectInt(250, 200, 500, 400);
        Assert.True(CenteringCalculator.IsWithinTolerance(work, exact, exact, 0));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CenteringCalculator.IsWithinTolerance(work, actual, actual, -1));
    }

    [Fact]
    public void Tolerance_WithInvisibleBorders_ComparesOuterTopLeft()
    {
        var work = new RectInt(0, 0, 1000, 1000);

        // 偏移 (-13, -31)，目标外左上角 (248, 288)。
        var shiftedByOne = new RectInt(249, 289, 500, 400);
        var visibleShiftedByOne = new RectInt(262, 320, 477, 361);
        var result = CenteringCalculator.Calculate(work, shiftedByOne, visibleShiftedByOne);
        Assert.Equal(new RectInt(248, 288, 500, 400), result.TargetOuterBounds);
        Assert.True(result.IsAlreadyCentered);
        Assert.False(result.NeedsMove);

        var shiftedByTwo = new RectInt(250, 288, 500, 400);
        var visibleShiftedByTwo = new RectInt(263, 319, 477, 361);
        var offResult = CenteringCalculator.Calculate(work, shiftedByTwo, visibleShiftedByTwo);
        Assert.Equal(new RectInt(248, 288, 500, 400), offResult.TargetOuterBounds);
        Assert.False(offResult.IsAlreadyCentered);
        Assert.True(offResult.NeedsMove);
    }

    [Fact]
    public void ResultFlags_ReflectCurrentPositionAndTolerance()
    {
        var work = new RectInt(0, 0, 1000, 800);
        var exact = new RectInt(300, 250, 400, 300);
        var oneOff = new RectInt(301, 251, 400, 300);
        var twoOff = new RectInt(302, 250, 400, 300);

        var exactResult = CenteringCalculator.Calculate(work, exact, exact);
        Assert.True(exactResult.IsAlreadyCentered);
        Assert.False(exactResult.NeedsMove);
        Assert.Equal(exact, exactResult.TargetOuterBounds);

        var oneOffResult = CenteringCalculator.Calculate(work, oneOff, oneOff);
        Assert.True(oneOffResult.IsAlreadyCentered);
        Assert.False(oneOffResult.NeedsMove);
        Assert.Equal(exact, oneOffResult.TargetOuterBounds);

        var twoOffResult = CenteringCalculator.Calculate(work, twoOff, twoOff);
        Assert.False(twoOffResult.IsAlreadyCentered);
        Assert.True(twoOffResult.NeedsMove);
    }

    public static IEnumerable<object[]> InvalidGeometry()
    {
        var valid = new RectInt(0, 0, 100, 100);
        yield return new object[] { new RectInt(0, 0, 0, 100), valid, valid };
        yield return new object[] { new RectInt(0, 0, 100, 0), valid, valid };
        yield return new object[] { new RectInt(0, 0, -10, 100), valid, valid };
        yield return new object[] { valid, new RectInt(0, 0, 0, 100), valid };
        yield return new object[] { valid, new RectInt(0, 0, 100, -1), valid };
        yield return new object[] { valid, valid, new RectInt(0, 0, 0, 100) };
        yield return new object[] { valid, valid, new RectInt(0, 0, 100, 0) };
        yield return new object[] { valid, valid, new RectInt(0, 0, -5, 100) };
    }

    [Theory]
    [MemberData(nameof(InvalidGeometry))]
    public void Calculate_WithInvalidRectangles_ThrowsAndTryCalculateReturnsFalse(
        RectInt workArea,
        RectInt outerBounds,
        RectInt visibleBounds)
    {
        Assert.Throws<ArgumentException>(() => CenteringCalculator.Calculate(workArea, outerBounds, visibleBounds));
        Assert.False(CenteringCalculator.TryCalculate(workArea, outerBounds, visibleBounds, out var result));
        Assert.Equal(default, result);
        Assert.Throws<ArgumentException>(() =>
            CenteringCalculator.IsWithinTolerance(workArea, outerBounds, visibleBounds));
    }

    [Fact]
    public void TryCalculate_WithValidInput_MatchesCalculate()
    {
        var work = new RectInt(-1920, 0, 1920, 1080);
        var outer = new RectInt(100, 200, 816, 616);
        var visible = new RectInt(108, 208, 800, 600);

        Assert.True(CenteringCalculator.TryCalculate(work, outer, visible, out var result));
        Assert.Equal(CenteringCalculator.Calculate(work, outer, visible), result);
        Assert.Equal(new RectInt(-1360, 240, 800, 600), result.TargetVisibleBounds);
        Assert.Equal(new RectInt(-1368, 232, 816, 616), result.TargetOuterBounds);
    }

    [Fact]
    public void Calculate_WhenTargetWouldOverflowInt32_ThrowsArgumentException()
    {
        var work = new RectInt(int.MaxValue - 100, 0, 500, 500);
        var rect = new RectInt(0, 0, 100, 100);

        Assert.Throws<ArgumentException>(() => CenteringCalculator.Calculate(work, rect, rect));
        Assert.False(CenteringCalculator.TryCalculate(work, rect, rect, out _));
    }

    [Fact]
    public void RectInt_ExposesEdgesAreaAndOffset()
    {
        var rect = new RectInt(-10, -20, 30, 40);

        Assert.Equal(-10, rect.Left);
        Assert.Equal(-20, rect.Top);
        Assert.Equal(20, rect.Right);
        Assert.Equal(20, rect.Bottom);
        Assert.True(rect.HasArea);
        Assert.False(rect.IsEmpty);
        Assert.Equal(new RectInt(-5, -25, 30, 40), rect.Offset(5, -5));

        Assert.False(new RectInt(0, 0, 0, 10).HasArea);
        Assert.True(new RectInt(0, 0, 0, 10).IsEmpty);
        Assert.True(new RectInt(0, 0, 10, -1).IsEmpty);
        Assert.Equal(new PointInt(3, -4), new PointInt(3, -4));
        Assert.NotEqual(new PointInt(3, -4), new PointInt(4, -3));
    }
}
