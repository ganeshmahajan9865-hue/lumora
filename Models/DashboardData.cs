using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace Lumora.Models
{
    [DataContract]
    public class ScheduleItem
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Title { get; set; }
        [DataMember] public string StartTime { get; set; }
        [DataMember] public string EndTime { get; set; }
        [DataMember] public string Category { get; set; }
        [DataMember] public string Location { get; set; }

        public TimeSpan ParsedStart
        {
            get
            {
                TimeSpan t;
                return TimeSpan.TryParse(StartTime, out t) ? t : TimeSpan.FromHours(9);
            }
        }

        public TimeSpan ParsedEnd
        {
            get
            {
                TimeSpan t;
                return TimeSpan.TryParse(EndTime, out t) ? t : ParsedStart.Add(TimeSpan.FromHours(1));
            }
        }
    }

    [DataContract]
    public class TaskItem
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Title { get; set; }
        [DataMember] public bool IsCompleted { get; set; }
        [DataMember] public string Priority { get; set; } // "High", "Medium", "Low"
        [DataMember] public string DueLabel { get; set; }
        [DataMember] public string CreatedAt { get; set; }
    }

    [DataContract]
    public class ReminderItem
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string Title { get; set; }
        [DataMember] public string DueIso { get; set; }
        [DataMember] public bool IsDone { get; set; }
        [DataMember] public bool Notified { get; set; }
        [DataMember] public bool IsImportant { get; set; }

        public DateTime DueTime
        {
            get
            {
                DateTime dt;
                if (DateTime.TryParse(DueIso, out dt)) return dt;
                return DateTime.Now.AddMinutes(30);
            }
            set
            {
                DueIso = value.ToString("yyyy-MM-ddTHH:mm:ss");
            }
        }
    }

    [DataContract]
    public class WidgetLayout
    {
        [DataMember] public string Key { get; set; }
        [DataMember] public string Type { get; set; }
        [DataMember] public double X { get; set; }
        [DataMember] public double Y { get; set; }
        [DataMember] public double Width { get; set; }
        [DataMember] public double Height { get; set; }
        [DataMember] public bool IsVisible { get; set; }

        public WidgetLayout()
        {
            IsVisible = true;
        }
    }

    [DataContract]
    public class DashboardSettings
    {
        [DataMember] public bool DarkGlass { get; set; }
        [DataMember] public string GlassMode { get; set; } // "Refract" or "Pure"
        [DataMember] public string PinMode { get; set; }   // "Desktop", "Normal", "Top"
        [DataMember] public bool IsLocked { get; set; }
        [DataMember] public bool SnapToGrid { get; set; }
        [DataMember] public double WindowLeft { get; set; }
        [DataMember] public double WindowTop { get; set; }
        [DataMember] public double WindowWidth { get; set; }
        [DataMember] public double WindowHeight { get; set; }
        [DataMember] public string Scratchpad { get; set; }
        [DataMember] public bool PlaySound { get; set; }
        [DataMember] public List<WidgetLayout> Layouts { get; set; }

        public DashboardSettings()
        {
            DarkGlass = true;
            GlassMode = "Refract";
            PinMode = "Normal";
            IsLocked = false;
            SnapToGrid = true;
            WindowLeft = 0;
            WindowTop = 0;
            WindowWidth = 1536;
            WindowHeight = 864;
            Scratchpad = "";
            PlaySound = true;
            Layouts = new List<WidgetLayout>();
        }
    }

    [DataContract]
    public class DashboardData
    {
        [DataMember] public List<ScheduleItem> Schedule { get; set; }
        [DataMember] public List<TaskItem> Tasks { get; set; }
        [DataMember] public List<ReminderItem> Reminders { get; set; }
        [DataMember] public DashboardSettings Settings { get; set; }

        public DashboardData()
        {
            Schedule = new List<ScheduleItem>();
            Tasks = new List<TaskItem>();
            Reminders = new List<ReminderItem>();
            Settings = new DashboardSettings();
        }
    }

    public class RecentAppEntry
    {
        public string Name { get; set; }
        public string ExecutablePath { get; set; }
        public string WindowTitle { get; set; }
        public string Subtitle { get; set; }
        public DateTime LastUsed { get; set; }
        public ImageSource Icon { get; set; }
        public string Monogram { get; set; }
        public bool IsRunning { get; set; }
        public IntPtr WindowHandle { get; set; }
        public int ProcessId { get; set; }
    }
}
