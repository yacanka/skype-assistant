using System;
using System.Threading;
using System.Threading.Tasks;

namespace Askai
{
    public class AiService
    {
        public async Task<string> SendStreamingRequestAsync(string prompt, Action<string> onChunk, CancellationToken token)
        {
            if (prompt.Contains("TEST_DELAY"))
            {
                onChunk("partial");
                await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
            }
            if (prompt.Contains("TEST_FAILURE"))
                throw new InvalidOperationException("request-secret");
            if (prompt.Contains("TEST_EMPTY"))
                return "  ";
            return FakeDependency.Echo(prompt);
        }
    }
}
