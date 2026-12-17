using System;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HintServiceMeow.Core.Enum;
using HintServiceMeow.Core.Models;
using HintServiceMeow.Core.Models.Arguments;
using HintServiceMeow.Core.Models.Hints;
using HintServiceMeow.Core.Utilities.Parser;
using HintServiceMeow.Core.Utilities.Tools;
using HintServiceMeow.Tests.Core.Utilities.TestDoubles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace HintServiceMeow.Tests.Core.Utilities.Parser;

[TestClass]
public class HintParserTests
{
    private const float AspectRatio = 16f / 9f;

    [TestMethod]
    [DataRow(@"<size=125%><b>Title</b></size>\n<size=75%>Приятной игры!</size>", 0f, 850f, 43.375f, 26.025f)]
    [DataRow(@"<align=left><size=75%><b>Title</b></size>\n<size=50%>Раунд идёт: 01:23</size></align>", -355f, 80f, 26.025f, 17.35f)]
    public void ParseToMessage_PercentageSizesMatchMeasuredLineSpacing(
        string text, float x, float y, float titleHeight, float captionHeight)
    {
        var hint = new DynamicHint { Text = text, FontSize = 1, TargetX = x, TargetY = y };
        HintCollection collection = new();
        collection.AddHint("hud", hint);
        var content = new HintParser().ParseToMessage(new HintParserArgument(collection, AspectRatio)).Content;

        // Only match positioned lines, excluding the parser's top and bottom placeholders.
        var offsets = Regex.Matches(content, @"<pos=[^>]+><line-height=0><voffset=([^>]+)>");
        Assert.AreEqual(2, offsets.Count, content);
        float top = float.Parse(offsets[0].Groups[1].Value, CultureInfo.InvariantCulture);
        float bottom = float.Parse(offsets[1].Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.AreEqual(captionHeight, top - bottom, 0.1f, content);
        Assert.AreEqual(700f - y, bottom, 0.1f, content);
        Assert.AreEqual(titleHeight + captionHeight, new CoordinateTools().GetTextHeight(hint), 0.001f);
    }

    [TestMethod]
    public void ParseToMessage_WhenHiddenAndEmptyHintsExist_FiltersThemOut()
    {
        // Arrange
        HintCollection collection = new();
        collection.AddHint("a", new Hint { Text = "visible" });
        collection.AddHint("a", new Hint { Hide = true, Text = "hidden" });
        collection.AddHint("a", new Hint { Text = "" });
        HintParserArgument arg = new(collection, AspectRatio);

        HintParser parser = new();

        // Act
        HintParserResult result = parser.ParseToMessage(arg);

        // Assert
        StringAssert.Contains(result.Content, "visible");
        Assert.IsFalse(result.Content.Contains("hidden"));
    }

    [TestMethod]
    public void ParseToMessage_WhenIllegalTagsPresent_RemovesThem()
    {
        // Arrange
        HintCollection collection = new();
        collection.AddHint("a", new Hint { Text = "<line-height=10><voffset=20>Y</voffset>" });
        HintParserArgument arg = new(collection, AspectRatio);

        HintParser parser = new();

        // Act
        HintParserResult result = parser.ParseToMessage(arg);

        // Assert
        Assert.IsFalse(result.Content.Contains("<line-height=10>"));
        StringAssert.Contains(result.Content, "Y");
    }

    [TestMethod]
    public void ParseToMessage_WhenMultipleHints_SortsByVisualBottomPosition()
    {
        // Arrange
        HintCollection collection = new();
        Hint low = new() { Text = "low", YCoordinate = 100 };
        Hint high = new() { Text = "high", YCoordinate = 400 };
        collection.AddHint("a", high);
        collection.AddHint("a", low);
        HintParserArgument arg = new(collection, AspectRatio);

        HintParser parser = new(coordinateTool: new StubCoordinateTools { YConverter = (h, _) => h.YCoordinate });

        // Act
        HintParserResult result = parser.ParseToMessage(arg);

        // Assert
        Assert.IsTrue(result.Content.IndexOf("low", StringComparison.Ordinal) < result.Content.IndexOf("high", StringComparison.Ordinal));
    }

    [TestMethod]
    public void ParseToMessage_WhenDynamicHintHasNoFreePosition_AppliesHideStrategy()
    {
        // Arrange
        HintCollection collection = new();
        collection.AddHint("a", new Hint { Text = "blocker", YCoordinate = 100, XCoordinate = 0 });
        collection.AddHint("a", new DynamicHint
        {
            Text = "dynamic",
            TargetX = 0,
            TargetY = 100,
            LeftBoundary = 0,
            RightBoundary = 0,
            TopBoundary = 100,
            BottomBoundary = 100,
            Strategy = DynamicHintStrategy.Hide,
        });
        HintParserArgument arg = new(collection, AspectRatio);

        StubCoordinateTools tools = new() { TextWidth = _ => 1000, TextHeight = _ => 500, YConverter = (h, _) => h.YCoordinate };
        HintParser parser = new(coordinateTool: tools);

        // Act
        HintParserResult result = parser.ParseToMessage(arg);

        // Assert
        Assert.IsFalse(result.Content.Contains("dynamic"));
    }

    [TestMethod]
    [Ignore("Behavior changed. No extra close tag needed after CloseUnclosedTag appear.")]
    public void ParseToMessage_WhenMultipleGroups_InsertsGroupStyleResetBetweenGroups()
    {
        // Arrange
        HintCollection collection = new();
        collection.AddHint("a", new Hint { Text = "<b>g1" });
        collection.AddHint("b", new Hint { Text = "g2" });
        HintParserArgument arg = new(collection, AspectRatio);

        HintParser parser = new();

        // Act
        HintParserResult result = parser.ParseToMessage(arg);

        // Assert
        StringAssert.Contains(result.Content, "</align></size></b></i>");
    }

    [TestMethod]
    public void ParseToMessage_WhenCompletes_ReturnsAllRentedBuildersToPool()
    {
        // Arrange
        RecordingPool<StringBuilder> sbPool = new(() => new StringBuilder());
        RecordingPool<RichTextParser> parserPool = new(() => new RichTextParser());

        HintCollection collection = new();
        collection.AddHint("a", new Hint { Text = "hello" });
        HintParserArgument arg = new(collection, AspectRatio);

        HintParser parser = new(stringBuilderPool: sbPool, richTextParserPool: parserPool);

        // Act
        _ = parser.ParseToMessage(arg);

        // Assert
        Assert.AreEqual(sbPool.RentCount, sbPool.ReturnCount);
        Assert.AreEqual(parserPool.RentCount, parserPool.ReturnCount);
    }
}
