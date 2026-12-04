using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Nivorak
{
    internal interface ICalendarService
    {
        bool IsConnected { get; }
        string AccountId { get; }
        string AccountEmail { get; }
        Task ConnectAsync(string options, CancellationToken token);
        void Disconnect();
        Task<List<CalendarEvent>> ListDayAsync(DateTime localDay);
        Task SaveEventAsync(string eventId, string title, string notes, DateTimeOffset start, DateTimeOffset end);
        Task DeleteEventAsync(string eventId);
    }
}
