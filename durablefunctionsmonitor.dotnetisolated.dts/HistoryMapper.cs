// Copyright (c) Viswanath Balusu.
// Licensed under the MIT license.

using DurableTask.Core;
using DurableTask.Core.History;
using CoreHistoryEvent = DurableTask.Core.History.HistoryEvent;
using DfmHistoryEvent = DurableFunctionsMonitor.DotNetIsolated.HistoryEvent;

namespace DurableFunctionsMonitor.DotNetIsolated.Dts
{
    /// <summary>
    /// Turns the history the Durable Task Scheduler hands out (the Durable Task Framework's own events, one per
    /// state change) into the records DfMon shows: a scheduled task or sub-orchestration is merged with the event
    /// that completed it, and the bookkeeping events (episode markers, bare completions) are not shown.
    /// The result is what the XXXHistory table reader produces for Azure Storage and what the SQL reader produces for MSSQL.
    /// </summary>
    internal static class HistoryMapper
    {
        public static IEnumerable<DfmHistoryEvent> ToDfmHistory(IEnumerable<CoreHistoryEvent> history)
        {
            var events = history.ToList();

            // The event that finished each scheduled task or sub-orchestration, found by what it points at
            var completions = new Dictionary<int, CoreHistoryEvent>();
            foreach (var evt in events)
            {
                int? scheduledId = evt switch
                {
                    TaskCompletedEvent e => e.TaskScheduledId,
                    TaskFailedEvent e => e.TaskScheduledId,
                    SubOrchestrationInstanceCompletedEvent e => e.TaskScheduledId,
                    SubOrchestrationInstanceFailedEvent e => e.TaskScheduledId,
                    _ => null
                };

                if (scheduledId.HasValue)
                {
                    completions[scheduledId.Value] = evt;
                }
            }

            // Needed to tell how long the execution took when it ends
            DateTimeOffset? executionStartedAt = null;

            int position = -1;
            foreach (var evt in events)
            {
                position++;
                DfmHistoryEvent result = null;

                switch (evt)
                {
                    case TaskScheduledEvent scheduled:
                        result = Scheduled(scheduled, scheduled.Name, scheduled.Input, null, completions);
                        break;

                    case SubOrchestrationInstanceCreatedEvent created:
                        result = Scheduled(created, created.Name, created.Input, created.InstanceId, completions);
                        break;

                    case ExecutionStartedEvent started:
                        executionStartedAt = Utc(started.Timestamp);
                        result = Create(started, started.Name, started.Input);
                        break;

                    case ExecutionCompletedEvent completed:
                        result = Create(completed, null, null);
                        result.EventType = ExecutionCompletedEventType(completed);
                        result.Result = completed.Result;
                        result.Details = completed.FailureDetails != null ? FormatFailure(completed.FailureDetails) : null;
                        SetDuration(result, executionStartedAt);
                        break;

                    case ExecutionTerminatedEvent terminated:
                        result = Create(terminated, null, terminated.Input);
                        SetDuration(result, executionStartedAt);
                        break;

                    case TimerCreatedEvent timerCreated:
                        result = Create(timerCreated, null, null);
                        result.FireAt = Utc(timerCreated.FireAt);
                        break;

                    case TimerFiredEvent timerFired:
                        result = Create(timerFired, null, null);
                        result.TimerId = timerFired.TimerId;
                        result.FireAt = Utc(timerFired.FireAt);
                        break;

                    case EventRaisedEvent raised:
                        result = Create(raised, raised.Name, raised.Input);
                        break;

                    case EventSentEvent sent:
                        result = Create(sent, sent.Name, sent.Input);
                        result.SubOrchestrationId = sent.InstanceId;
                        break;

                    // What the other providers show for a suspend, a resume and a rewind: the reason, as the input
                    case ExecutionSuspendedEvent suspended:
                        result = Create(suspended, null, suspended.Reason);
                        break;

                    case ExecutionResumedEvent resumed:
                        result = Create(resumed, null, resumed.Reason);
                        break;

                    case ExecutionRewoundEvent rewound:
                        result = Create(rewound, null, rewound.Reason);
                        break;
                }

                // Everything else - OrchestratorStarted/Completed and the bare completions - is either merged
                // into what it completes or not an event of the history DfMon shows
                if (result != null)
                {
                    // The scheduler does not number its history rows the way a table or a SQL schema does. A history
                    // is append-only, though, so an event's position in it never changes, and that is a number
                    // that addresses it for as long as the execution lives (which is what restart-in-place needs).
                    result.SequenceNumber = position;

                    yield return result;
                }
            }
        }

        private static DfmHistoryEvent Scheduled(
            CoreHistoryEvent scheduled,
            string name,
            string input,
            string subOrchestrationId,
            Dictionary<int, CoreHistoryEvent> completions)
        {
            var result = Create(scheduled, name, input);
            result.SubOrchestrationId = subOrchestrationId;

            if (completions.TryGetValue(scheduled.EventId, out var completion))
            {
                // The merged event is dated and typed by what completed it, and remembers when it was scheduled
                result.ScheduledTime = Utc(scheduled.Timestamp);
                result.Timestamp = Utc(completion.Timestamp);
                result.EventType = completion.EventType.ToString();
                result.DurationInMs = (result.Timestamp - result.ScheduledTime.Value).TotalMilliseconds;

                switch (completion)
                {
                    case TaskCompletedEvent e:
                        result.Result = e.Result;
                        break;
                    case SubOrchestrationInstanceCompletedEvent e:
                        result.Result = e.Result;
                        break;
                    case TaskFailedEvent e:
                        result.Details = FormatFailure(e.FailureDetails, e.Reason, e.Details);
                        break;
                    case SubOrchestrationInstanceFailedEvent e:
                        result.Details = FormatFailure(e.FailureDetails, e.Reason, e.Details);
                        break;
                }
            }

            return result;
        }

        private static DfmHistoryEvent Create(CoreHistoryEvent evt, string name, string input)
        {
            return new DfmHistoryEvent
            {
                // Set by ToDfmHistory, which knows the event's position
                SequenceNumber = null,
                Timestamp = Utc(evt.Timestamp),
                EventType = evt.EventType.ToString(),
                EventId = evt.EventId,
                Name = name,
                Input = input
            };
        }

        /// <summary>
        /// The Durable Task Framework records a failed or continued execution as an ExecutionCompleted event
        /// with a status; DfMon shows them under the names the other providers use.
        /// </summary>
        private static string ExecutionCompletedEventType(ExecutionCompletedEvent evt)
        {
            switch (evt.OrchestrationStatus)
            {
                case OrchestrationStatus.Failed:
                    return "ExecutionFailed";
                case OrchestrationStatus.ContinuedAsNew:
                    return "ContinueAsNew";
                case OrchestrationStatus.Terminated:
                    return "ExecutionTerminated";
                default:
                    return "ExecutionCompleted";
            }
        }

        private static void SetDuration(DfmHistoryEvent evt, DateTimeOffset? executionStartedAt)
        {
            if (executionStartedAt.HasValue)
            {
                evt.ScheduledTime = executionStartedAt;
                evt.DurationInMs = (evt.Timestamp - executionStartedAt.Value).TotalMilliseconds;
            }
        }

        /// <summary>
        /// What the Details column of a failed record holds in the other providers: the exception, stack trace included
        /// </summary>
        internal static string FormatFailure(FailureDetails failure, string reason = null, string details = null)
        {
            if (failure != null)
            {
                string head = string.IsNullOrEmpty(failure.ErrorType) ? failure.ErrorMessage : $"{failure.ErrorType}: {failure.ErrorMessage}";
                return string.IsNullOrEmpty(failure.StackTrace) ? head : $"{head}{Environment.NewLine}{failure.StackTrace}";
            }

            if (!string.IsNullOrEmpty(details))
            {
                return details;
            }

            return reason;
        }

        internal static DateTimeOffset Utc(DateTime timestamp)
        {
            // DurableTask.Core stamps events in UTC, but a value read back from a service may arrive 'Unspecified'
            return new DateTimeOffset(timestamp.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(timestamp, DateTimeKind.Utc) : timestamp.ToUniversalTime());
        }
    }
}
