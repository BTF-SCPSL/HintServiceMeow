using System;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using HintServiceMeow.Core.Enum;
using HintServiceMeow.Core.Models;
using HintServiceMeow.Core.Models.Arguments;
using HintServiceMeow.Core.Models.Hints;
using HintServiceMeow.Core.Utilities.Parser;
using HintServiceMeow.Core.Utilities.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HintServiceMeow.Tests.Core.Utilities.Parser;

[TestClass]
public class AspectRatioTests
{
    private const float Wide = 16f / 9f;
    private const float Narrow = 4f / 3f;
    private readonly HintParser parser = new();

    [TestMethod]
    public void ScreenTrackingLog_BeforePluginEnable_IsSafe()
    {
        // The loader has not yet set Plugin.Instance or its configuration.
        new Logger().Debug("[ScpslScreenResolution] Aspect ratio synchronization coroutine started.");
    }

    private string Render(float ratio, params AbstractHint[] hints)
    {
        var collection = new HintCollection();
        foreach (var hint in hints)
            collection.AddHint("hud", hint);
        return parser.ParseToMessage(new HintParserArgument(collection, ratio)).Content;
    }

    private static float[] Values(string content, string tag) =>
        Regex.Matches(content, "<" + tag + @"=(-?[\d.]+)>").Cast<Match>()
            .Select(m => float.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)).ToArray();

    [TestMethod]
    [DataRow(16, 9, -355f)]
    [DataRow(16, 10, -259f)]
    [DataRow(4, 3, -115f)]
    [DataRow(21, 9, -655f)]
    [DataRow(2560, 1080, -675f)]
    public void DynamicHint_PreservesBothInsets(int width, int height, float expected)
    {
        var left = new DynamicHint
        {
            TargetX = -355, TargetY = 80, FontSize = 1,
            Text = @"<align=left><size=75%><b>Title</b></size>\n<size=50%>Раунд идёт: 01:23</size></align>"
        };
        var right = new DynamicHint { TargetX = 355, TargetY = 850, Text = "<align=right>Online 30/40</align>" };
        string content = Render((float)width / height, left, right);
        CollectionAssert.AreEqual(new[] { expected, expected, 0f }, Values(content, "pos"), content);
        CollectionAssert.AreEqual(new[] { expected }, Values(content, "space"), content);
        CollectionAssert.AreEqual(new[] { 9999f, 637.4f, 620f, -150f, -9999f }, Values(content, "voffset"), content);
        Assert.AreEqual(-355f, left.TargetX);
        Assert.AreEqual(355f, right.TargetX);
    }

    [TestMethod]
    public void MixedAlignment_RoundTripDoesNotAccumulateOffsets()
    {
        var hint = new DynamicHint { Text = "<align=left>L</align><br>M\n<align=right>R</align>" };
        string original = Render(Wide, hint);
        string narrow = Render(Narrow, hint);
        CollectionAssert.AreEqual(new[] { 240f, 0f, -240f }, Values(narrow, "pos"), narrow);
        CollectionAssert.AreEqual(new[] { 240f }, Values(narrow, "space"), narrow);
        Assert.AreEqual(original, Render(Wide, hint));
        Assert.AreEqual(narrow, Render(Narrow, hint));
    }

    [TestMethod]
    public void NativeAlignment_UsesEdgeOnceAndInlineCenterOverridesIt()
    {
        var hint = new Hint { Alignment = HintAlignment.Left, XCoordinate = 5, Text = "L\n<align=center>C</align>\nL" };
        CollectionAssert.AreEqual(new[] { -355f, 5f, -355f }, Values(Render(Wide, hint), "pos"));
        CollectionAssert.AreEqual(new[] { -115f, 5f, -115f }, Values(Render(Narrow, hint), "pos"));
        hint.Alignment = HintAlignment.Right;
        hint.XCoordinate = -5;
        hint.Text = "R";
        CollectionAssert.AreEqual(new[] { -355f }, Values(Render(Wide, hint), "space"));
        hint.Text = "A much longer right-aligned line";
        CollectionAssert.AreEqual(new[] { -115f }, Values(Render(Narrow, hint), "space"));
    }

    [TestMethod]
    public void DisabledAdaptationAndCenteredTextAreStable()
    {
        var fixedHint = new DynamicHint { TargetX = -355, ResolutionOption = ResolutionOption.None,
            Text = "<align=left>L</align>\n<align=right>R</align>" };
        string original = Render(Wide, fixedHint);
        CollectionAssert.AreEqual(new[] { -355f, -355f }, Values(original, "pos"));
        Assert.AreEqual(0, Values(original, "space").Length);
        Assert.AreEqual(original, Render(Narrow, fixedHint));
        Assert.AreEqual(original, Render(Narrow, new DynamicHint(fixedHint)));
        var centered = new DynamicHint { Text = "Welcome", TargetX = 25 };
        Assert.AreEqual(Render(Wide, centered), Render(Narrow, centered));
    }

    [TestMethod]
    public void MixedRows_DoNotBlockEmptySpaceBetweenEdges()
    {
        var hud = new Hint { Text = "<align=left><mspace=20>L</mspace></align>\n<align=right><mspace=20>R</mspace></align>",
            YCoordinate = 80, YCoordinateAlign = HintVerticalAlign.Bottom };
        var middle = new DynamicHint { Text = "<mspace=20>M</mspace>", TargetY = 80,
            TopBoundary = 80, BottomBoundary = 80, LeftBoundary = 0, RightBoundary = 0 };
        StringAssert.Contains(Render(Narrow, hud, middle), ">M<");
    }

    [TestMethod]
    public void CollisionCache_RechecksRightEdgeAfterResize()
    {
        var fixedHint = new Hint { Text = "<mspace=20>A</mspace>", XCoordinate = 0,
            Alignment = HintAlignment.Right, YCoordinate = 100, YCoordinateAlign = HintVerticalAlign.Bottom };
        var moving = new DynamicHint { Text = "<align=right><mspace=20>B</mspace></align>",
            TargetX = 355, TargetY = 100, TopBoundary = 100, BottomBoundary = 130 };
        // The fixed right edge at +600 intersects the cached row's 100-unit margin only at 4:3.
        var blocker = new Hint { Text = "<mspace=20>C</mspace>", Alignment = HintAlignment.Right,
            YCoordinate = 130, YCoordinateAlign = HintVerticalAlign.Bottom, ResolutionOption = ResolutionOption.None };
        string wide = Render(Wide, fixedHint, moving, blocker);
        StringAssert.Contains(wide, ">B<");
        Assert.IsFalse(Render(Narrow, fixedHint, moving, blocker).Contains(">B<"));
        StringAssert.Contains(Render(Wide, fixedHint, moving, blocker), ">B<");
    }

    [TestMethod]
    public void LiteralTagInNoParseDoesNotMoveText()
    {
        var hint = new Hint { Text = "<noparse><align=left>Example</align></noparse>" };
        CollectionAssert.AreEqual(new[] { 0f }, Values(Render(Narrow, hint), "pos"));
    }

    [TestMethod]
    public void UnknownRatio_DoesNotProduceInvalidCoordinates()
    {
        var hint = new DynamicHint { TargetX = -355, Text = "<align=left>Test</align>" };
        foreach (float ratio in new[] { 0f, float.NaN, float.PositiveInfinity })
            Assert.AreEqual(Render(Wide, hint), Render(ratio, hint));
    }

    [TestMethod]
    public void RightAlignment_LongLineKeepsAdvanceWithinTextField()
    {
        var hint = new DynamicHint { Text = "<align=right><mspace=50>" + new string('X', 20) + "</mspace></align>" };
        string text = Render(Narrow, hint);
        float lead = Values(text, "pos").Single();
        float tail = Values(text, "space").Single();
        float advance = lead + 1000 + tail;
        Assert.IsTrue(advance <= 1200f);
        Assert.AreEqual(360f, 600f + lead + 1000 - advance);
        StringAssert.Contains(text, "<size=0>.</size></align>");
    }

    [TestMethod]
    public void ClosingTagBeforeBreakKeepsLastVisibleAlignment()
    {
        var lines = new CoordinateTools().GetLineInfos(
            "<align=left>A\nB</align>\nC\n<align=right>D</align>\n<align=left>E</align>F", 20);
        CollectionAssert.AreEqual(new[] { HintAlignment.Left, HintAlignment.Left, HintAlignment.Center,
            HintAlignment.Right, HintAlignment.Center }, lines.Select(l => l.Style.Alignment).ToArray());
    }

    [TestMethod]
    public void Overlap_IsCheckedAtAdaptedEdgeAndRecheckedOnReturn()
    {
        // At 4:3 the native left edge is -720. The inline hint moves from -955 to -715.
        var obstacle = new Hint { Text = "<mspace=30>X</mspace>", Alignment = HintAlignment.Left,
            ResolutionOption = ResolutionOption.None, XCoordinate = -115, YCoordinateAlign = HintVerticalAlign.Bottom,
            YCoordinate = 80 };
        var moving = new DynamicHint { Text = "<align=left><mspace=30>Y</mspace></align>",
            TargetX = -355, TargetY = 80, LeftBoundary = -355, RightBoundary = -355,
            TopBoundary = 80, BottomBoundary = 80, Strategy = DynamicHintStrategy.Hide };
        StringAssert.Contains(Render(Wide, obstacle, moving), ">Y<");
        Assert.IsFalse(Render(Narrow, obstacle, moving).Contains(">Y<"));
        StringAssert.Contains(Render(Wide, obstacle, moving), ">Y<");
    }
}
