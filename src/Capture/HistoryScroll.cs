using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Automation;

namespace SkypeAssistant
{
    internal sealed class HistoryScrollIncompleteException : InvalidOperationException
    {
        internal HistoryScrollIncompleteException(Exception cause = null)
            : base("Skype geçmişi baştan sona taranamadı.", cause) { }
    }

    internal sealed class HistoryLine
    {
        internal readonly string Id;
        internal readonly string Text;

        internal HistoryLine(AutomationElement element, string text)
        {
            Id = SkypeCapture.RuntimeKey(element);
            Text = text;
        }
    }

    internal sealed class HistoryScroll
    {
        private readonly Func<double> position;
        private readonly Func<double> step;
        private readonly Action<double> setPosition;
        private readonly Action advanceOne;

        private HistoryScroll(Func<double> position, Func<double> step, Action<double> setPosition, Action advanceOne)
        {
            this.position = position;
            this.step = step;
            this.setPosition = setPosition;
            this.advanceOne = advanceOne;
        }

        internal static HistoryScroll Find(AutomationElement element, bool allowScrollbar)
        {
            object raw;
            if (element.TryGetCurrentPattern(ScrollPattern.Pattern, out raw))
            {
                var scroll = (ScrollPattern)raw;
                if (scroll.Current.VerticallyScrollable)
                    return new HistoryScroll(() => scroll.Current.VerticalScrollPercent,
                        () => 50 * scroll.Current.VerticalViewSize / (100 - scroll.Current.VerticalViewSize),
                        value => scroll.SetScrollPercent(ScrollPattern.NoScroll, value),
                        () => scroll.ScrollVertical(ScrollAmount.SmallIncrement));
            }
            if (!allowScrollbar)
                return null;
            RangeValuePattern bar = null;
            var scrollbars = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ScrollBar);
            foreach (AutomationElement candidate in element.FindAll(TreeScope.Descendants, scrollbars))
            {
                if (candidate.Current.IsOffscreen || candidate.Current.Orientation != OrientationType.Vertical ||
                    !candidate.TryGetCurrentPattern(RangeValuePattern.Pattern, out raw))
                    continue;
                var range = (RangeValuePattern)raw;
                var info = range.Current;
                if (info.IsReadOnly || !(info.Maximum > info.Minimum) || !(info.SmallChange > 0))
                    continue;
                if (bar != null)
                    return null;
                bar = range;
            }
            if (bar == null)
                return null;
            Func<double> scale = () => 100 / (bar.Current.Maximum - bar.Current.Minimum);
            return new HistoryScroll(() => (bar.Current.Value - bar.Current.Minimum) * scale(),
                () => Math.Max(bar.Current.SmallChange, Math.Floor(bar.Current.LargeChange / 2)) * scale(),
                value => bar.SetValue(bar.Current.Minimum + value / scale()),
                () => bar.SetValue(Math.Min(bar.Current.Maximum, bar.Current.Value + bar.Current.SmallChange)));
        }

        internal List<HistoryLine> Read(Func<List<HistoryLine>> readPage, Action verifyConversation, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            double original = position();
            if (!(original >= 0 && original <= 100.001))
                throw new HistoryScrollIncompleteException();
            original = Math.Min(100, original);
            var history = new List<HistoryLine>();
            try
            {
                if (original > 0.001 && Move(() => setPosition(0), original) > 0.001)
                    throw new HistoryScrollIncompleteException();
                double current = position();
                while (true)
                {
                    cancellation.ThrowIfCancellationRequested();
                    verifyConversation();
                    List<HistoryLine> page = readPage();
                    for (int index = Overlap(history, page); index < page.Count; ++index)
                        history.Add(page[index]);
                    if (current >= 99.999)
                        return history;

                    double increment = step();
                    double next = increment > 0 ? Move(() => setPosition(Math.Min(100, current + increment)), current) : current;
                    if (next <= current)
                        next = Move(advanceOne, current);
                    if (!(next > current))
                        throw new HistoryScrollIncompleteException();
                    current = next;
                }
            }
            finally
            {
                verifyConversation();
                double current = position();
                if (Math.Abs(original - current) > 0.001)
                    Move(() => setPosition(original), current);
            }
        }

        private double Move(Action change, double previous)
        {
            try { change(); }
            catch (InvalidOperationException ex) { throw new HistoryScrollIncompleteException(ex); }
            double current = position();
            for (int attempt = 0; attempt < 20 && current == previous; ++attempt)
            {
                Thread.Sleep(15);
                current = position();
            }
            return current;
        }

        private static int Overlap(List<HistoryLine> history, List<HistoryLine> page)
        {
            for (int count = Math.Min(history.Count, page.Count); count > 0; --count)
            {
                int first = history.Count - count;
                int index = 0;
                while (index < count && history[first + index].Id == page[index].Id &&
                    history[first + index].Text == page[index].Text)
                    ++index;
                if (index == count)
                    return count;
            }
            return 0;
        }

    }
}
