namespace HintServiceMeow.Core.Utilities.Parser
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Text;
    using HintServiceMeow.Core.Enum;
    using HintServiceMeow.Core.Interface;
    using HintServiceMeow.Core.Models.Arguments;
    using HintServiceMeow.Core.Models.Hints;
    using HintServiceMeow.Core.Models.Parser.Style;
    using HintServiceMeow.Core.Models.Parser.ValueObject;
    using HintServiceMeow.Core.Models.Transition;
    using HintServiceMeow.Core.Models.UnityAdaptors.Parameters;
    using HintServiceMeow.Core.Utilities.Pools;
    using HintServiceMeow.Core.Utilities.Tools;
    using HintServiceMeow.Core.Utilities.UnityAdaptors;

    /// <summary>
    /// Used to parse AbstractHint to rich text message.
    /// </summary>
    internal class HintParser : IHintParser
    {
        private const string PlaceholderTop = "<line-height=0><voffset=9999>P</voffset>";
        private const string PlaceholderBottom = "<line-height=0><voffset=-9999>P</voffset>";

        private readonly ICache<Guid, (float, float)> dynamicHintPositionCache;
        private readonly ICoordinateTools coordinateTool;
        private readonly IPool<StringBuilder> stringBuilderPool;
        private readonly IPool<RichTextParser> richTextParserPool;
        private readonly IPool<Hint> hintPool;
        private readonly List<Hint> rentedHints = new List<Hint>(128);

        // For ParseToMessage method
        private readonly Dictionary<Guid, RichTextParserResult> parsedHints = new();
        private readonly List<TextArea> dynamicHintColliders = new(128);
        private readonly List<Hint> orderedHintGroups = new(128); // Use Null to seperate groups
        private readonly List<HintSortData> sortBuffer = new(128);
        private readonly List<Hint> orderedHints = new(128);
        private readonly List<DynamicHint> dynamicHints = new(128);

        // For ParseToHint method
        private readonly Queue<(float, float)> queue = new();
        private readonly HashSet<(float, float)> visited = new();

        // For hint parameter handling
        private readonly List<IParameter> hintParameters = new(128);
        private int parameterIndex = 0;

        // For animation
        private string formatString = "F1"; // 1 decimal place
        private bool useIntegral = false; // Use float or int for animated value

        // For ParseToRichText method
        private RichTextParserSetting settingTemplate = new RichTextParserSetting(
            TextMeshStyle.Default,
            Array.Empty<Tuple<string, IParameter>>(),
            ["line-height"],
            ["a", "allcaps", "alpha", "b", "color", "font", "font-weight", "gradient", "i", "lowercase", "mark", "s", "smallcaps", "style", "u", "uppercase", "link"],
            true); // Tags that does not affect the size of the text are ignored.

        /// <summary>
        /// Initializes a new instance of the <see cref="HintParser"/> class.
        /// </summary>
        /// <param name="dynamicHintPositionCache">Optional cache for dynamic hint positions.</param>
        /// <param name="coordinateTool">Optional coordinate calculation tool.</param>
        /// <param name="stringBuilderPool">Optional pool for StringBuilder instances.</param>
        /// <param name="richTextParserPool">Optional pool for RichTextParser instances.</param>
        /// <param name="hintPool">Optional pool for Hint instances.</param>
        public HintParser(
            ICache<Guid, (float, float)>? dynamicHintPositionCache = null,
            ICoordinateTools? coordinateTool = null,
            IPool<StringBuilder>? stringBuilderPool = null,
            IPool<RichTextParser>? richTextParserPool = null,
            IPool<Hint>? hintPool = null)
        {
            this.dynamicHintPositionCache = dynamicHintPositionCache ?? new Cache<Guid, (float, float)>(500);
            this.coordinateTool = coordinateTool ?? new CoordinateTools();
            this.stringBuilderPool = stringBuilderPool ?? StringBuilderPool.Instance;
            this.richTextParserPool = richTextParserPool ?? RichTextParserPool.Instance;
            this.hintPool = hintPool ?? HintPool.Instance;
        }

        /// <summary>
        /// Parses the hint collection into a message result ready for display.
        /// </summary>
        /// <param name="arg">The argument containing the hint collection and screen layout parameters.</param>
        /// <returns>A <see cref="HintParserResult"/> containing the rendered message and parameters.</returns>
        public HintParserResult ParseToMessage(HintParserArgument arg)
        {
            StringBuilder messageBuilder = stringBuilderPool.Rent();
            try
            {
                return BuildMessage(arg, messageBuilder);
            }
            finally
            {
                Clear();
                stringBuilderPool.Return(messageBuilder);
            }
        }

        private HintParserResult BuildMessage(HintParserArgument arg, StringBuilder messageBuilder)
        {
            IReadOnlyList<IReadOnlyList<AbstractHint>> allGroups = arg.Collection.AllGroups;

            Logger.Instance.Debug($"[HintParser] Start parsing hints. Total groups: {allGroups.Count}. Screen Ratio (X/Y): {arg.ScreenXyRatio}.");

            for (int i = 0; i < allGroups.Count; i++)
            {
                for (int j = 0; j < allGroups[i].Count; j++)
                {
                    if (allGroups[i][j] is Hint { Hide: false } hint && !string.IsNullOrEmpty(hint.Content.GetText()))
                    {
                        var parsed = ParseLines(hint, hint.Alignment);
                        parsedHints[hint.Guid] = parsed;
                        var areas = MeasureLines(hint, parsed, arg.ScreenXyRatio);
                        Reserve(areas, hint.XCoordinate, coordinateTool.GetYCoordinate(hint, HintVerticalAlign.Bottom));
                    }
                }
            }

            for (int i = 0; i < allGroups.Count; i++)
            {
                if (allGroups[i].Count == 0)
                {
                    continue; // Don't add empty group
                }

                for (int j = 0; j < allGroups[i].Count; j++)
                {
                    // Filter invisible hints
                    if (allGroups[i][j] is null || allGroups[i][j].Hide || string.IsNullOrEmpty(allGroups[i][j].Content.GetText()))
                        continue;

                    if (allGroups[i][j] is Hint s)
                        orderedHints.Add(s);
                    else if (allGroups[i][j] is DynamicHint d)
                        dynamicHints.Add(d);
                }

                // Convert Dynamic Hint
                Comparison<DynamicHint> dynamicHintPriorityComparer = (a, b) => b.Priority - a.Priority;
                dynamicHints.Sort(dynamicHintPriorityComparer);

                for (int j = 0; j < dynamicHints.Count; j++)
                {
                    Hint? handledDH = ParseToHint(dynamicHints[j], dynamicHintColliders, arg.ScreenXyRatio);

                    if (handledDH is null)
                        continue;

                    orderedHints.Add(handledDH);
                }

                for (int j = 0; j < orderedHints.Count; j++)
                {
                    sortBuffer.Add(new HintSortData(orderedHints[j], coordinateTool.GetYCoordinate(orderedHints[j], HintVerticalAlign.Bottom)));
                }

                // Sort and add to ordered hint groups
                sortBuffer.Sort();

                for (int j = 0; j < sortBuffer.Count; j++)
                {
                    orderedHintGroups.Add(sortBuffer[j].Hint);
                }

                orderedHintGroups.Add(null!);

                // Reset buffers for next group
                orderedHints.Clear();
                dynamicHints.Clear();
                sortBuffer.Clear();
            }

            messageBuilder.AppendLine(PlaceholderTop); // Place Holder

            for (int i = 0; i < orderedHintGroups.Count; i++)
            {
                // When a group ends
                if (orderedHintGroups[i] is null)
                {
                    continue;
                }

                ParseToRichText(orderedHintGroups[i], messageBuilder, arg.ScreenXyRatio);
            }

            messageBuilder.AppendLine(PlaceholderBottom); // Place Holder

            return new HintParserResult(messageBuilder.ToString(), hintParameters.ToArray());
        }

        private RichTextParserResult ParseLines(AbstractHint hint, HintAlignment alignment)
        {
            RichTextParser parser = richTextParserPool.Rent();
            try
            {
                settingTemplate.Parameters = hint.Parameters.ToArray();
                settingTemplate.DefaultStyle.CharStyle.FontSize = hint.FontSize;
                settingTemplate.DefaultStyle.LineStyle.Alignment = alignment;
                return parser.ParseText(hint.Content.GetText() ?? string.Empty, settingTemplate);
            }
            finally
            {
                richTextParserPool.Return(parser);
            }
        }

        private float LineOffset(AbstractHint hint, HintAlignment alignment, float ratio)
        {
            if (hint.ResolutionOption != ResolutionOption.Offset || !(ratio >= 1f) || float.IsInfinity(ratio))
                return 0;

            float offset = coordinateTool.GetEdgeOffset(ratio, alignment);
            // Hint.Alignment uses an inset from the edge. Inline alignment in a centred
            // hint (including DynamicHint) already includes the reference offset in X.
            if (hint is not Hint fixedHint || fixedHint.Alignment == HintAlignment.Center)
                offset -= coordinateTool.GetEdgeOffset(CoordinateTools.ReferenceRatio, alignment);

            return offset;
        }

        // Store one rectangle per row relative to the plugin's unmodified anchor.
        // A mixed left/right hint must not reserve the empty space between rows.
        private readonly struct Row(TextArea bounds, float xScale)
        {
            public TextArea At(float x, float y) => new()
            {
                Left = bounds.Left + x * xScale,
                Right = bounds.Right + x * xScale,
                Top = bounds.Top + y,
                Bottom = bounds.Bottom + y,
            };
        }

        private Row[] MeasureLines(AbstractHint hint, RichTextParserResult parsed, float ratio)
        {
            var lines = parsed.LineInfos;
            var rows = new Row[lines.Length];
            float bottom = 0;
            float spacing = hint.LineHeight;
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                var line = lines[i];
                float width = line.Width;
                float height = line.Height;
                var alignment = line.Style.Alignment;
                float offset = LineOffset(hint, alignment, ratio);
                // TMP subtracts half the advance for centred text and the full
                // advance for right justification. A fixed right line ignores pos.
                float left = alignment switch
                {
                    HintAlignment.Left => -CoordinateTools.CanvasHalfWidth + offset,
                    HintAlignment.Right => CoordinateTools.CanvasHalfWidth + offset - width,
                    _ => -width / 2,
                };
                float scale = alignment switch
                {
                    HintAlignment.Center => 0.5f,
                    HintAlignment.Right when hint.ResolutionOption == ResolutionOption.None => 0f,
                    _ => 1f,
                };
                rows[i] = new Row(new TextArea
                {
                    Left = left, Right = left + width, Top = bottom - height, Bottom = bottom,
                }, scale);
                bottom -= height + spacing;
            }
            return rows;
        }

        private void Reserve(Row[] rows, float x, float y)
        {
            foreach (var row in rows)
            {
                TextArea area = row.At(x, y);
                if (area.Right > area.Left && area.Bottom > area.Top)
                    dynamicHintColliders.Add(area);
            }
        }

        private Hint? ParseToHint(DynamicHint dynamicHint, IList<TextArea> colliders, float xyRatio)
        {
            var parsed = ParseLines(dynamicHint, HintAlignment.Center);
            var rows = MeasureLines(dynamicHint, parsed, xyRatio);
            var target = (x: dynamicHint.TargetX, y: dynamicHint.TargetY);
            float left = dynamicHint.LeftMargin, right = dynamicHint.RightMargin;
            float top = dynamicHint.TopMargin, bottom = dynamicHint.BottomMargin;
            bool anchored = dynamicHint.ResolutionOption == ResolutionOption.Offset
                && Array.Exists(parsed.LineInfos, l => l.Style.Alignment is HintAlignment.Left or HintAlignment.Right);

            bool Available((float x, float y) position)
            {
                foreach (var row in rows)
                {
                    TextArea area = row.At(position.x, position.y);
                    if (area.Right <= area.Left || area.Bottom <= area.Top)
                        continue;
                    area.Left -= left;
                    area.Right += right;
                    area.Top -= top;
                    area.Bottom += bottom;
                    for (int i = 0; i < colliders.Count; i++)
                        if (area.HasIntersection(colliders[i]))
                            return false;
                }
                return true;
            }

            Hint Place((float x, float y) position)
            {
                Hint hint = hintPool.Rent();
                rentedHints.Add(hint);
                hint.GetFromDynamicHint(dynamicHint, position.x, position.y);
                parsedHints[hint.Guid] = parsed;
                Reserve(rows, position.x, position.y);
                return hint;
            }

            if (Available(target))
            {
                dynamicHintPositionCache.TryRemove(dynamicHint.Guid, out _);
                return Place(target);
            }

            // The cache contains raw coordinates. Recheck the current screen's
            // line rectangles and boundaries even when the hint ID is unchanged.
            if (dynamicHintPositionCache.TryGet(dynamicHint.Guid, out var cached)
                && (anchored ? cached.Item1 == target.x :
                    cached.Item1 >= dynamicHint.LeftBoundary && cached.Item1 <= dynamicHint.RightBoundary)
                && cached.Item2 >= dynamicHint.TopBoundary && cached.Item2 <= dynamicHint.BottomBoundary
                && Available(cached))
                return Place(cached);

            queue.Clear();
            visited.Clear();
            queue.Enqueue(target);
            while (queue.TryDequeue(out var position))
            {
                if (!visited.Add(position))
                    continue;

                if (Available(position))
                {
                    dynamicHintPositionCache.Add(dynamicHint.Guid, position);
                    return Place(position);
                }

                var (x, y) = position;
                if (y + 10 <= dynamicHint.BottomBoundary)
                    queue.Enqueue((x, y + 10));
                if (y - 10 >= dynamicHint.TopBoundary)
                    queue.Enqueue((x, y - 10));

                // Lateral moves would change the requested edge inset.
                if (anchored)
                    continue;
                if (x + 50 <= dynamicHint.RightBoundary)
                    queue.Enqueue((x + 50, y));
                if (x - 50 >= dynamicHint.LeftBoundary)
                    queue.Enqueue((x - 50, y));
            }

            return dynamicHint.Strategy == DynamicHintStrategy.StayInPosition ? Place(target) : null;
        }

        private float GetVOffset(Hint hint, HintVerticalAlign align)
        {
            return 700
                - coordinateTool.GetYCoordinate(hint, align)// Start at the top of the first line
                + hint.LineHeight;// Add extra line height on top of the first line so that the line height will not be calculated for the first line
        }

        private float GetCurrentVOffset(Hint hint, HintVerticalAlign align)
        {
            float yCoordinate = hint.VOffsetTransitionState == null ?
                hint.YCoordinate
                : coordinateTool.GetYCoordinate(hint.VOffsetTransitionState.CurrentValue);

            return 700
                - coordinateTool.GetYCoordinate(yCoordinate, coordinateTool.GetTextHeight(hint), hint.YCoordinateAlign, HintVerticalAlign.Top)// Start at the top of the first line
                + hint.LineHeight;// Add extra line height on top of the first line so that the line height will not be calculated for the first line
        }

        private void ParseToRichText(Hint hint, StringBuilder messageBuilder, float xyRatio)
        {
            // Use the very same text and per-line style that were checked for collisions.
            if (!parsedHints.TryGetValue(hint.Guid, out var result))
                result = ParseLines(hint, hint.Alignment);

            // Offset parameter index
            parameterIndex += result.ParameterIndex;

            // Add parameters used in hint content to the list
            hintParameters.AddRange(result.Parameters);

            if (result.LineInfos.Length == 0)
                return;

            // Add default size/alignment
            messageBuilder.Append("<size=");
            hint.FontSizeTransitionState = AddTransition(messageBuilder, hint.CurrentFontSize, hint.FontSize, hint.FontSizeTransition, hint.FontSizeTransitionState);
            messageBuilder.Append('>');

            switch (hint.Alignment)
            {
                case HintAlignment.Left: messageBuilder.Append("<align=left>"); break;
                case HintAlignment.Right: messageBuilder.Append("<align=right>"); break;
            }

            // Get the bottom y coordinate of first line
            float vOffset = GetVOffset(hint, HintVerticalAlign.Top);

            // Get the current v offset
            float fromVOffset = GetCurrentVOffset(hint, HintVerticalAlign.Top);

            bool coordinateTransitionStateAdded = false;

            for (int i = 0; i < result.LineInfos.Length; i++)
            {
                vOffset -= result.LineInfos[i].Height + hint.LineHeight; // Move y coordinate to the bottom of the line
                fromVOffset -= result.LineInfos[i].Height + hint.LineHeight; // Move from coordinate to the bottom of the line

                if (string.IsNullOrEmpty(result.LineInfos[i].CleanText))
                    continue;

                var line = result.LineInfos[i];
                float offset = LineOffset(hint, line.Style.Alignment, xyRatio);
                bool alignRight = hint.ResolutionOption == ResolutionOption.Offset
                    && line.Style.Alignment == HintAlignment.Right && line.CharacterInfos.Length > 0;

                messageBuilder.Append("<pos=");
                if (alignRight)
                {
                    // Allow room for a positive trailing space on narrower screens.
                    // TMP cancels this leading position during right justification.
                    float lead = Math.Min(0f, hint.XCoordinate + offset);
                    messageBuilder.Append(lead.ToString(formatString, CultureInfo.InvariantCulture));
                }
                else
                    AppendHorizontalPosition(offset, 1);
                messageBuilder.Append('>');

                messageBuilder.Append("<line-height=0>"); // Make sure each line will not affect each other's position

                // Y coordinate
                messageBuilder.Append("<voffset=");
                if (!coordinateTransitionStateAdded)// Only add transition state for the first line
                    hint.VOffsetTransitionState = AddTransition(messageBuilder, fromVOffset, vOffset, hint.YCoordinateTransition, hint.VOffsetTransitionState);
                else
                    AddTransition(messageBuilder, fromVOffset, vOffset, hint.YCoordinateTransition, hint.VOffsetTransitionState);
                messageBuilder.Append('>');

                messageBuilder.Append(line.CleanText);

                if (alignRight && (hint.XCoordinate + offset != 0 || hint.XCoordinateTransition != null))
                {
                    // TMP right justification cancels a leading <pos>. Shift the
                    // last advance instead, without reducing space for the text.
                    // A zero-size glyph records the advance even after </align>.
                    messageBuilder.Append("<align=right><space=");
                    AppendHorizontalPosition(offset, -1);
                    messageBuilder.Append("><size=0>.</size></align>");
                }
                coordinateTransitionStateAdded = true;

                messageBuilder.Append("</voffset>"); // End Y coordinate

                messageBuilder.AppendLine(); // Break line
            }

            // End default alignment/size
            if (hint.Alignment != HintAlignment.Center)
                messageBuilder.Append("</align>");
            messageBuilder.Append("</size>");

            void AppendHorizontalPosition(float offset, float direction)
            {
                var state = AddTransition(messageBuilder, hint.CurrentXCoordinate, hint.XCoordinate,
                    hint.XCoordinateTransition, hint.XCoordinateTransitionState, offset, direction);
                if (!coordinateTransitionStateAdded)
                    hint.XCoordinateTransitionState = state;
            }
        }

        private void Clear()
        {
            // Return rented hints to pool
            for (int i = 0; i < rentedHints.Count; i++)
            {
                hintPool.Return(rentedHints[i]);
            }

            parsedHints.Clear();
            rentedHints.Clear();
            sortBuffer.Clear();
            orderedHints.Clear();
            dynamicHints.Clear();
            orderedHintGroups.Clear();
            dynamicHintColliders.Clear();
            parameterIndex = 0;
            hintParameters.Clear();
        }

        private TransitionState? AddTransition(
            StringBuilder sb,
            float from,
            float to,
            Transition? transition,
            TransitionState? transitionState,
            float offset = 0, float direction = 1)
        {
            // If there's no transition, just return the target value
            if (transition is null)
            {
                sb.Append(((to + offset) * direction).ToString(formatString, CultureInfo.InvariantCulture));
                return null;
            }

            // Check if previous transition state is aiming for same target value.
            // If so, we believe that they are same transition. Keep the same transition.
            double startTime = NetworkTimeCache.Time;
            if (transitionState is not null
                && transitionState.ToValue == to)
            {
                startTime = transitionState.StartTime;
                from = transitionState.FromValue;
            }

            // If target value is different, start a new transition from current value.
            // Keep the shared transition state in plugin coordinates. Transform
            // only the generated curve, independently for each line and player.
            IAnimationCurve curve = transition.GetCurve((from + offset) * direction, (to + offset) * direction);
            sb.Append('{').Append(parameterIndex).Append('}');
            parameterIndex++;
            hintParameters.Add(new AnimationParameter(startTime, curve, formatString, useIntegral));

            return new TransitionState(transition, from, to, startTime);
        }
    }
}
