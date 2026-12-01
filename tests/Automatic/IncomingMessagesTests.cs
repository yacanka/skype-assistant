using System;
using System.Linq;

namespace SkypeAssistant
{
    internal static class IncomingMessagesTests
    {
        private static int checks;

        private static WatchMessage Row(string id, string text = null, bool outgoing = false)
        {
            return new WatchMessage(id, text ?? id, outgoing);
        }

        private static WatchReading Chat(string key, params WatchMessage[] rows)
        {
            return new WatchReading(key, "Chat", String.Join("\r\n", rows.Select(row => row == null ? "" : row.Text)), rows);
        }

        private static void Check(bool expected, bool actual, string name)
        {
            if (expected != actual)
                throw new Exception(name + " expected " + expected + ", got " + actual);
            checks++;
        }

        private static void AppendAndDirection()
        {
            var monitor = new IncomingMessages();
            var first = Row("1", "Yes");
            var second = Row("2", "Yes");
            var outgoing = Row("3", "Yes", true);
            Check(false, monitor.Observe(Chat("A", first)), "Start with existing message");
            Check(false, monitor.Observe(Chat("A", Row("1", "Yes"))), "Equivalent snapshot");
            Check(true, monitor.Observe(Chat("A", first, second)), "Different message with identical text");
            Check(false, monitor.Observe(Chat("A", first, second)), "Repeated poll");
            Check(false, monitor.Observe(Chat("A", first, second, outgoing)), "Self reply");
            Check(false, monitor.Observe(Chat("A", first, second, outgoing, Row("4"), Row("5", "Done", true))), "Batch ending with self reply");
            Check(true, monitor.Observe(Chat("A", first, second, outgoing, Row("4"), Row("5", "Done", true), Row("6"))), "Incoming after self reply");
        }

        private static void Baselines()
        {
            var monitor = new IncomingMessages();
            Check(false, monitor.Observe(Chat("A")), "Known empty conversation");
            Check(true, monitor.Observe(Chat("A", Row("1"))), "First incoming in empty conversation");
            Check(false, monitor.Observe(Chat("B", Row("1"), Row("2"))), "Conversation switch");
            Check(false, monitor.Observe(null), "No readable conversation");
            Check(false, monitor.Observe(Chat("B", Row("1"), Row("2"), Row("3"))), "Restore after capture gap");
            monitor.Reset();
            Check(false, monitor.Observe(Chat("B", Row("1"), Row("2"), Row("3"), Row("4"))), "Restart watcher");
            Check(false, monitor.Observe(Chat("B", Row("3"), Row("3"))), "Ambiguous duplicate identity");
            Check(false, monitor.Observe(Chat("B", Row("4"), Row("5"))), "Reseed after ambiguity");
            Check(false, monitor.Observe(Chat("B", Row("4"), null)), "Missing row");
            Check(false, monitor.Observe(Chat("B", Row("4"), Row("6"))), "Reseed after partial reading");
        }

        private static void HistoryChanges()
        {
            var monitor = new IncomingMessages();
            var a = Row("a");
            var b = Row("b");
            var c = Row("c");
            Check(false, monitor.Observe(Chat("A", a, b, c)), "Initial history");
            Check(false, monitor.Observe(Chat("A", a, b)), "Scroll back");
            Check(false, monitor.Observe(Chat("A", a, b, c)), "Scroll forward to previous tail");
            Check(false, monitor.Observe(Chat("A", Row("history"), a, b, c)), "Earlier history loaded");
            Check(false, monitor.Observe(Chat("A", a, Row("b", "edited"), c, Row("d"))), "Edited overlap");
            Check(false, monitor.Observe(Chat("A", Row("new-id", "d"))), "Recreated rows");
            Check(false, monitor.Observe(Chat("A", Row("x"), Row("y"))), "No overlap");
            Check(true, monitor.Observe(Chat("A", Row("x"), Row("y"), Row("z"))), "New append after reseeding");
            Check(false, monitor.Observe(Chat("A", Row("z"), Row("y"), Row("next"))), "Previously seen row reordered after tail");
        }

        private static void SlidingWindow()
        {
            var monitor = new IncomingMessages();
            var rows = Enumerable.Range(1, 45).Select(i => Row(i.ToString())).ToArray();
            Check(false, monitor.Observe(Chat("A", rows.Take(20).ToArray())), "Full initial window");
            Check(true, monitor.Observe(Chat("A", rows.Skip(1).Take(20).ToArray())), "Window shifted one row");
            Check(true, monitor.Observe(Chat("A", rows.Skip(20).Take(20).ToArray())), "Single retained anchor");
            Check(false, monitor.Observe(Chat("A", rows.Skip(40).ToArray())), "Completely replaced window");
        }

        internal static void Main()
        {
            AppendAndDirection();
            Baselines();
            HistoryChanges();
            SlidingWindow();
            Console.WriteLine("{0} incoming message checks passed.", checks);
        }
    }
}
