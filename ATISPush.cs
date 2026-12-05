using System;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using vatSysToolbox;
using vatSysToolbox.BackgroundWork;
using vatSysToolbox.Infrastructure;

namespace ATISPlugin
{
    // Sends ATISs to ozserver as they go live (PUT), at the same address they're read from. Each push replaces the
    // airport's last one, so nothing is sent when an ATIS goes. ozserver doesn't check what it's sent, so
    // ATISControl only sends what it has checked itself. Fire and forget, as with reading: whatever happens to a
    // request, nothing is shown or retried.
    internal static class ATISPush
    {
        public static void Put(string icao, JObject body) => Send(HttpMethod.Put, icao, body);

        // Who's sending.
        public static JObject Client => new JObject
        {
            ["name"] = "vatSys ATIS Plugin",
            ["version"] = typeof(ATISPush).Assembly.GetName().Version.ToString(2)
        };

        private static void Send(HttpMethod method, string icao, JObject body)
        {
            var url = SavedATIS.Url + Uri.EscapeDataString(icao);

            var json = body.ToString(Formatting.None);

            // Started on a thread of its own: the queue's timeout only applies once the work has started, and the
            // framework resolves the host before the request's timeout applies, so a dead DNS could otherwise hold
            // up the queue (or, without the queue, the GUI thread this is called on).
            Func<CancellationToken, Task> push = cancel => Task.Run(() => Push(method, url, json, cancel));

            try
            {
                if (Queued(push)) return;
            }
            catch
            {
                // The toolbox couldn't be set up: sent on its own, as before the queue.
            }

            push(CancellationToken.None);
        }

        // One push at a time, in the order they were made, so a later ATIS can't be overtaken by an earlier one and
        // leave the older one on ozserver. One that runs over the timeout is given up on, so the rest aren't held up.
        // Kept apart so that a toolbox that can't load fails here, inside Send's try.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool Queued(Func<CancellationToken, Task> push) =>
            PushQueue.Queue.Value?.Enqueue(push, SavedATIS.Timeout, "ozserver push") == true;

        private static async Task Push(HttpMethod method, string url, string json, CancellationToken cancel)
        {
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                using (var request = new HttpRequestMessage(method, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") })
                {
                    timeout.CancelAfter(SavedATIS.Timeout);

                    using (await SavedATIS.Client.SendAsync(request, timeout.Token).ConfigureAwait(false)) { }
                }
            }
            catch
            {
                // ozserver down or refusing: the ATIS is on the network all the same.
            }
        }

        private static class PushQueue
        {
            // No error reporter: a push that fails is dropped without a word, like any other ozserver failure.
            public static readonly Lazy<WorkQueue> Queue = new Lazy<WorkQueue>(() =>
            {
                try
                {
                    return new WorkQueue(NullErrorReporter.Instance, NullLogger<WorkQueue>.Instance, new SystemClock(),
                        defaultTimeout: SavedATIS.Timeout, stopGracePeriod: TimeSpan.FromSeconds(1), abandonTimedOutWork: true);
                }
                catch
                {
                    return null;
                }
            });
        }
    }
}
