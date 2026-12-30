using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;
using Lumora.Models;

namespace Lumora.Services
{
    public static class DataStore
    {
        private static readonly string DataDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Lumora");

        private static readonly string DataFile = Path.Combine(DataDirectory, "lumora_data.json");

        public static string GetDataDirectory()
        {
            if (!Directory.Exists(DataDirectory))
            {
                Directory.CreateDirectory(DataDirectory);
            }
            return DataDirectory;
        }

        public static DashboardData Load()
        {
            try
            {
                if (File.Exists(DataFile))
                {
                    DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(DashboardData));
                    using (FileStream fs = File.OpenRead(DataFile))
                    {
                        DashboardData loaded = serializer.ReadObject(fs) as DashboardData;
                        if (loaded != null)
                        {
                            if (loaded.Schedule == null) loaded.Schedule = new List<ScheduleItem>();
                            if (loaded.Tasks == null) loaded.Tasks = new List<TaskItem>();
                            if (loaded.Reminders == null) loaded.Reminders = new List<ReminderItem>();
                            if (loaded.Settings == null) loaded.Settings = new DashboardSettings();
                            if (string.IsNullOrEmpty(loaded.Settings.PinMode)) loaded.Settings.PinMode = "Normal";
                            if (string.IsNullOrEmpty(loaded.Settings.GlassMode)) loaded.Settings.GlassMode = "Refract";
                            if (loaded.Settings.Layouts == null) loaded.Settings.Layouts = new List<WidgetLayout>();
                            return loaded;
                        }
                    }
                }
            }
            catch
            {
            }

            DashboardData seeded = CreateSeedData();
            Save(seeded);
            return seeded;
        }

        public static void Save(DashboardData data)
        {
            try
            {
                GetDataDirectory();
                DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(DashboardData));
                string tempFile = DataFile + ".tmp";
                using (FileStream fs = File.Create(tempFile))
                {
                    serializer.WriteObject(fs, data);
                }
                if (File.Exists(DataFile))
                {
                    File.Delete(DataFile);
                }
                File.Move(tempFile, DataFile);
            }
            catch
            {
            }
        }

        private static DashboardData CreateSeedData()
        {
            DashboardData data = new DashboardData();
            DateTime now = DateTime.Now;
            DateTime hourSlot = new DateTime(now.Year, now.Month, now.Day, Math.Max(8, Math.Min(21, now.Hour)), 0, 0);

            data.Schedule.Add(new ScheduleItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Morning Planning & Inbox Zero",
                StartTime = "09:00",
                EndTime = "09:45",
                Category = "Personal",
                Location = "Desk"
            });

            data.Schedule.Add(new ScheduleItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Deep Focus: Product Architecture",
                StartTime = "10:00",
                EndTime = "12:00",
                Category = "Focus",
                Location = "Do Not Disturb"
            });

            data.Schedule.Add(new ScheduleItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Design Sync & Prototype Review",
                StartTime = "14:00",
                EndTime = "14:45",
                Category = "Meeting",
                Location = "Video Call"
            });

            data.Schedule.Add(new ScheduleItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Evening Wrap-up & Tomorrow List",
                StartTime = hourSlot.AddMinutes(30).ToString("HH:mm"),
                EndTime = hourSlot.AddMinutes(75).ToString("HH:mm"),
                Category = "Work",
                Location = "Lumora"
            });

            data.Tasks.Add(new TaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Review weekly goals and top 3 priorities",
                IsCompleted = true,
                Priority = "Medium",
                DueLabel = "Today",
                CreatedAt = now.ToString("o")
            });

            data.Tasks.Add(new TaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Finalize Liquid Glass widget layout",
                IsCompleted = false,
                Priority = "High",
                DueLabel = "Today",
                CreatedAt = now.ToString("o")
            });

            data.Tasks.Add(new TaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Reply to pending team messages",
                IsCompleted = false,
                Priority = "Medium",
                DueLabel = "6:00 PM",
                CreatedAt = now.ToString("o")
            });

            data.Tasks.Add(new TaskItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Back up project notes & documents",
                IsCompleted = false,
                Priority = "Low",
                DueLabel = "Tomorrow",
                CreatedAt = now.ToString("o")
            });

            data.Reminders.Add(new ReminderItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Hydrate & take a 5-minute stretch break",
                DueTime = now.AddMinutes(20),
                IsDone = false,
                Notified = false
            });

            data.Reminders.Add(new ReminderItem
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = "Plan tomorrow's focus block",
                DueTime = now.AddHours(1).AddMinutes(15),
                IsDone = false,
                Notified = false
            });

            data.Settings.Scratchpad = "Ship small, stay focused, enjoy the craft.";
            return data;
        }
    }
}
