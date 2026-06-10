using Microsoft.EntityFrameworkCore;
using System.Text;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace BeautyBot
{
    // ==================== МОДЕЛІ ДАНИХ ====================
    public class User
    {
        public int Id { get; set; }
        public long TelegramId { get; set; }
        public string? Name { get; set; }
        public string? Phone { get; set; }
        public string Role { get; set; } = "client";

        public List<Appointment> AppointmentsAsClient { get; set; } = new();
        public List<Appointment> AppointmentsAsMaster { get; set; } = new();
    }

    public class Service
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public int DurationMinutes { get; set; }
        public decimal Price { get; set; }
        public bool IsActive { get; set; } = true;

        public List<Appointment> Appointments { get; set; } = new();
    }

    public class Appointment
    {
        public int Id { get; set; }
        public DateTime StartTime { get; set; }
        public DateTime EndTime { get; set; }
        public string Status { get; set; } = "pending";

        public int ClientId { get; set; }
        public int ServiceId { get; set; }
        public int MasterId { get; set; }

        public User Client { get; set; } = null!;
        public Service Service { get; set; } = null!;
        public User Master { get; set; } = null!;
    }

    // ==================== КОНТЕКСТ БАЗИ ДАНИХ ====================
    public class AppDbContext : DbContext
    {
        public DbSet<User> Users { get; set; }
        public DbSet<Service> Services { get; set; }
        public DbSet<Appointment> Appointments { get; set; }

        protected override void OnConfiguring(DbContextOptionsBuilder options)
            => options.UseSqlite("Data Source=beautybot.db");

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<Appointment>()
                .HasOne(a => a.Client)
                .WithMany(u => u.AppointmentsAsClient)
                .HasForeignKey(a => a.ClientId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Appointment>()
                .HasOne(a => a.Master)
                .WithMany(u => u.AppointmentsAsMaster)
                .HasForeignKey(a => a.MasterId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<Appointment>()
                .HasOne(a => a.Service)
                .WithMany(s => s.Appointments)
                .HasForeignKey(a => a.ServiceId)
                .OnDelete(DeleteBehavior.Cascade);

            // Додаємо тестові послуги
            modelBuilder.Entity<Service>().HasData(
                new Service { Id = 1, Name = "Чоловіча стрижка", DurationMinutes = 30, Price = 450, IsActive = true },
                new Service { Id = 2, Name = "Жіноча стрижка", DurationMinutes = 60, Price = 800, IsActive = true },
                new Service { Id = 3, Name = "Манікюр", DurationMinutes = 60, Price = 600, IsActive = true },
                new Service { Id = 4, Name = "Педикюр", DurationMinutes = 90, Price = 800, IsActive = true },
                new Service { Id = 5, Name = "Фарбування волосся", DurationMinutes = 120, Price = 1800, IsActive = true }
            );

            // Додаємо тестових майстрів (TelegramId = 0 означає, що ID не вказано)
            modelBuilder.Entity<User>().HasData(
                new User { Id = 1, TelegramId = 0, Name = "Анна", Phone = "+38 (099) 111-22-33", Role = "master" },
                new User { Id = 2, TelegramId = 0, Name = "Дмитро", Phone = "+38 (099) 444-55-66", Role = "master" },
                new User { Id = 3, TelegramId = 0, Name = "Олена", Phone = "+38 (099) 777-88-99", Role = "master" }
            );
        }
    }

    // ==================== УПРАВЛІННЯ СТАНАМИ ====================
    public class UserState
    {
        public long UserId { get; set; }
        public string Action { get; set; } = "";
        public int? SelectedServiceId { get; set; }
        public int? SelectedMasterId { get; set; }
        public DateTime? SelectedDateTime { get; set; }
        public string? NewServiceName { get; set; }
        public string? NewMasterName { get; set; }
        public decimal? NewServicePrice { get; set; }
        public int? NewServiceDuration { get; set; }
    }

    // ==================== ГОЛОВНИЙ КЛАС ====================
    public class Program
    {
        private static ITelegramBotClient _bot = null!;
        private static Dictionary<long, UserState> _userStates = new();
        private static readonly string BotToken = "8661721444:AAHbpmqU9pjI9s35vCwbWHQs1y5wytkC8Qo";

        public static async Task Main()
        {
            Console.OutputEncoding = Encoding.UTF8;
            _bot = new TelegramBotClient(BotToken);

            using var db = new AppDbContext();
            await db.Database.EnsureCreatedAsync();

            Console.WriteLine("\n✓ Бот успішно запущено");
            Console.WriteLine($"База даних: beautybot.db");
            Console.WriteLine("Доступні майстри:");

            var masters = db.Users.Where(u => u.Role == "master").ToList();
            foreach (var master in masters)
            {
                Console.WriteLine($"  - {master.Name} (Telegram ID: {(master.TelegramId == 0 ? "не вказано" : master.TelegramId.ToString())})");
            }

            Console.WriteLine("\nБот готовий до роботи\n");

            var cts = new CancellationTokenSource();
            var receiverOptions = new ReceiverOptions
            {
                AllowedUpdates = Array.Empty<UpdateType>()
            };

            _bot.StartReceiving(HandleUpdateAsync, HandleErrorAsync, receiverOptions, cts.Token);

            Console.WriteLine("Натисніть Enter для зупинки бота...");
            Console.ReadLine();
            cts.Cancel();
        }

        private static async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken ct)
        {
            try
            {
                if (update.Message is { } message)
                    await HandleMessage(message, ct);
                else if (update.CallbackQuery is { } callback)
                    await HandleCallback(callback, ct);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Помилка: {ex.Message}");
            }
        }

        private static Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, CancellationToken ct)
        {
            Console.WriteLine($"Помилка: {exception.Message}");
            return Task.CompletedTask;
        }

        private static async Task HandleMessage(Message message, CancellationToken ct)
        {
            var chatId = message.Chat.Id;
            var text = message.Text ?? "";

            using var db = new AppDbContext();
            var user = db.Users.FirstOrDefault(u => u.TelegramId == chatId);

            if (user == null && text != "/start")
            {
                await _bot.SendTextMessageAsync(chatId, "❌ Будь ласка, почніть з команди /start");
                return;
            }

            // Обробка станів (введення даних)
            if (_userStates.TryGetValue(chatId, out var state))
            {
                if (state.Action == "adding_service_name")
                {
                    state.NewServiceName = text;
                    state.Action = "adding_service_price";
                    await _bot.SendTextMessageAsync(chatId, "Введіть ціну послуги (грн):");
                    return;
                }
                else if (state.Action == "adding_service_price")
                {
                    if (decimal.TryParse(text, out decimal price))
                    {
                        state.NewServicePrice = price;
                        state.Action = "adding_service_duration";
                        await _bot.SendTextMessageAsync(chatId, "Введіть тривалість (хвилин):");
                    }
                    else
                    {
                        await _bot.SendTextMessageAsync(chatId, "❌ Будь ласка, введіть коректну ціну");
                    }
                    return;
                }
                else if (state.Action == "adding_service_duration")
                {
                    if (int.TryParse(text, out int duration))
                    {
                        var newService = new Service
                        {
                            Name = state.NewServiceName!,
                            Price = state.NewServicePrice!.Value,
                            DurationMinutes = duration,
                            IsActive = true
                        };
                        db.Services.Add(newService);
                        await db.SaveChangesAsync();
                        _userStates.Remove(chatId);
                        await _bot.SendTextMessageAsync(chatId, $"✓ Послугу \"{state.NewServiceName}\" додано");
                        await ShowAdminMenu(chatId);
                    }
                    else
                    {
                        await _bot.SendTextMessageAsync(chatId, "❌ Будь ласка, введіть коректну тривалість");
                    }
                    return;
                }
                else if (state.Action == "adding_master")
                {
                    var newMaster = new User
                    {
                        TelegramId = 0,
                        Name = text,
                        Role = "master"
                    };
                    db.Users.Add(newMaster);
                    await db.SaveChangesAsync();
                    _userStates.Remove(chatId);
                    await _bot.SendTextMessageAsync(chatId, $"✓ Майстра {text} додано");
                    await ShowAdminMenu(chatId);
                    return;
                }
            }

            if (text == "/start")
            {
                if (user == null)
                {
                    var firstName = message.Chat.FirstName ?? "";
                    var lastName = message.Chat.LastName ?? "";
                    var username = message.Chat.Username ?? "";

                    string userName;
                    if (!string.IsNullOrEmpty(firstName) && !string.IsNullOrEmpty(lastName))
                        userName = $"{firstName} {lastName}";
                    else if (!string.IsNullOrEmpty(firstName))
                        userName = firstName;
                    else if (!string.IsNullOrEmpty(username))
                        userName = $"@{username}";
                    else
                        userName = $"User{chatId}";

                    user = new User
                    {
                        TelegramId = chatId,
                        Name = userName,
                        Role = "client"
                    };

                    db.Users.Add(user);
                    await db.SaveChangesAsync();

                    var keyboard = new ReplyKeyboardMarkup(new[]
                    {
                        new KeyboardButton[] { "📅 Записатись" },
                        new KeyboardButton[] { "📋 Мої записи", "ℹ️ Про студію" }
                    })
                    {
                        ResizeKeyboard = true
                    };

                    await ShowWelcomeMessage(chatId, keyboard, userName);
                    Console.WriteLine($"Новий користувач: {userName}");
                }
                else
                {
                    await ShowMainMenu(chatId, user.Role);
                }
                return;
            }

            // Головне меню
            switch (text)
            {
                case "📅 Записатись":
                case "📅 записатись":
                    await ShowServices(chatId);
                    break;
                case "📋 Мої записи":
                case "📋 мої записи":
                    await ShowMyAppointments(chatId);
                    break;
                case "ℹ️ Про студію":
                case "ℹ️ про студію":
                    await ShowAbout(chatId);
                    break;
                case "👨‍🎨 Панель майстра" when user?.Role == "master":
                case "👨‍🎨 панель майстра" when user?.Role == "master":
                    await ShowMasterMenu(chatId);
                    break;
                case "👑 Панель адміністратора" when user?.Role == "admin":
                case "👑 панель адміністратора" when user?.Role == "admin":
                    await ShowAdminMenu(chatId);
                    break;
                case "🏠 Головне меню":
                case "🏠 головне меню":
                    await ShowMainMenu(chatId, user?.Role ?? "client");
                    break;
                // КНОПКИ МАЙСТРА
                case "📅 Записи до мене" when user?.Role == "master":
                case "📅 записи до мене" when user?.Role == "master":
                    await ShowMasterAppointments(chatId);
                    break;
                case "📊 Моя статистика" when user?.Role == "master":
                case "📊 моя статистика" when user?.Role == "master":
                    await ShowMasterStats(chatId);
                    break;
                // КНОПКИ АДМІНІСТРАТОРА
                case "👥 Клієнти" when user?.Role == "admin":
                case "👥 клієнти" when user?.Role == "admin":
                    await ShowAllClients(chatId);
                    break;
                case "👨‍🎨 Майстри" when user?.Role == "admin":
                case "👨‍🎨 майстри" when user?.Role == "admin":
                    await ShowAllMasters(chatId);
                    break;
                case "📅 Записи" when user?.Role == "admin":
                case "📅 записи" when user?.Role == "admin":
                    await ShowAllAppointmentsAdmin(chatId);
                    break;
                case "📊 Статистика" when user?.Role == "admin":
                case "📊 статистика" when user?.Role == "admin":
                    await ShowAdminStats(chatId);
                    break;
                case "💼 Послуги" when user?.Role == "admin":
                case "💼 послуги" when user?.Role == "admin":
                    await ShowManageServices(chatId);
                    break;
                case "➕ Майстра" when user?.Role == "admin":
                case "➕ майстра" when user?.Role == "admin":
                    await AddMaster(chatId);
                    break;
                default:
                    await _bot.SendTextMessageAsync(chatId, "❓ Будь ласка, використовуйте кнопки меню");
                    break;
            }
        }

        // ==================== ВІТАЛЬНЕ ПОВІДОМЛЕННЯ З КАРТИНКОЮ ====================
        private static async Task ShowWelcomeMessage(long chatId, ReplyKeyboardMarkup keyboard, string userName)
        {
            var imagePath = "welcome.jpg";
            var caption = $"Вітаємо в BeautyFlow, {userName}! 💖\n\n" +
                          "BeautyFlow — сучасний салон краси,\n" +
                          "де стиль, комфорт та професіоналізм\n" +
                          "поєднуються в одному місці ✨\n\n" +
                          "💇‍♀️ Стрижки та укладки\n" +
                          "💅 Манікюр та педикюр\n" +
                          "🎨 Фарбування волосся\n" +
                          "👁 Догляд за віями та бровами\n" +
                          "🧴 Професійний beauty-догляд\n\n" +
                          "Оберіть дію нижче 👇";

            if (System.IO.File.Exists(imagePath))
            {
                using var stream = System.IO.File.OpenRead(imagePath);
                var file = new InputFileStream(stream);
                await _bot.SendPhotoAsync(chatId, file, caption: caption, replyMarkup: keyboard);
            }
            else
            {
                await _bot.SendTextMessageAsync(chatId, caption, replyMarkup: keyboard);
            }
        }

        // ==================== ФУНКЦІЇ КЛІЄНТА ====================
        private static async Task ShowServices(long chatId)
        {
            using var db = new AppDbContext();
            var services = db.Services.Where(s => s.IsActive).ToList();

            var buttons = new List<List<InlineKeyboardButton>>();
            foreach (var service in services)
            {
                buttons.Add(new List<InlineKeyboardButton>
                {
                    InlineKeyboardButton.WithCallbackData($"{service.Name} — {service.Price} грн / {service.DurationMinutes} хв", $"service_{service.Id}")
                });
            }

            var inlineKeyboard = new InlineKeyboardMarkup(buttons);
            await SendMessageWithImageAsync(chatId, "image/choice_service.jpg", "", replyMarkup: inlineKeyboard);
        }

        private static async Task ShowMasters(long chatId, int serviceId)
        {
            using var db = new AppDbContext();
            var masters = db.Users.Where(u => u.Role == "master").ToList();

            if (!masters.Any())
            {
                await _bot.SendTextMessageAsync(chatId, "На жаль, зараз немає доступних майстрів");
                return;
            }

            var buttons = new List<List<InlineKeyboardButton>>();
            foreach (var master in masters)
            {
                buttons.Add(new List<InlineKeyboardButton>
                {
                    InlineKeyboardButton.WithCallbackData($"{master.Name}", $"master_{master.Id}_{serviceId}")
                });
            }

            var inlineKeyboard = new InlineKeyboardMarkup(buttons);
            await SendMessageWithImageAsync(chatId, "image/choice_master.jpg", "", replyMarkup: inlineKeyboard);
        }

        private static async Task ShowDateSelection(long chatId)
        {
            var buttons = new List<List<InlineKeyboardButton>>();

            for (int i = 1; i <= 7; i++)
            {
                var date = DateTime.Today.AddDays(i);
                if (date.DayOfWeek != DayOfWeek.Sunday)
                {
                    var dayName = date.ToString("ddd", new System.Globalization.CultureInfo("uk-UA"));
                    buttons.Add(new List<InlineKeyboardButton>
                    {
                        InlineKeyboardButton.WithCallbackData($"{date:dd.MM} ({dayName})", $"date_{date:yyyy-MM-dd}")
                    });
                }
            }

            var inlineKeyboard = new InlineKeyboardMarkup(buttons);
            await SendMessageWithImageAsync(chatId, "image/choice_date.jpg", "", replyMarkup: inlineKeyboard);
        }

        private static async Task ShowTimeSelection(long chatId)
        {
            var state = _userStates[chatId];
            using var db = new AppDbContext();

            var service = await db.Services.FindAsync(state.SelectedServiceId);
            if (service == null) return;

            var date = state.SelectedDateTime!.Value;

            var timeSlots = new List<TimeSpan>();
            for (int hour = 10; hour <= 18; hour++)
            {
                timeSlots.Add(new TimeSpan(hour, 0, 0));
                timeSlots.Add(new TimeSpan(hour, 30, 0));
            }

            var buttons = new List<List<InlineKeyboardButton>>();
            foreach (var timeSlot in timeSlots)
            {
                var startTime = date.Date + timeSlot;
                var endTime = startTime.AddMinutes(service.DurationMinutes);

                if (endTime.Hour > 20) continue;

                var isBusy = await db.Appointments
                    .AnyAsync(a => a.MasterId == state.SelectedMasterId &&
                        a.Status != "cancelled" && a.Status != "completed" &&
                        ((a.StartTime <= startTime && a.EndTime > startTime) ||
                         (a.StartTime < endTime && a.EndTime >= endTime)));

                if (!isBusy && startTime > DateTime.Now.AddHours(1))
                {
                    buttons.Add(new List<InlineKeyboardButton>
                    {
                        InlineKeyboardButton.WithCallbackData($"{timeSlot:hh\\:mm}", $"time_{timeSlot:hh\\:mm}")
                    });
                }
            }

            if (!buttons.Any())
            {
                await _bot.SendTextMessageAsync(chatId, "На жаль, на цей день немає вільного часу. Оберіть іншу дату.");
                await ShowDateSelection(chatId);
                return;
            }

            var inlineKeyboard = new InlineKeyboardMarkup(buttons);
            await SendMessageWithImageAsync(chatId, "image/choice_time.jpg", "", replyMarkup: inlineKeyboard);
        }

        private static async Task CreateAppointment(long chatId)
        {
            var state = _userStates[chatId];
            using var db = new AppDbContext();

            var service = await db.Services.FindAsync(state.SelectedServiceId);
            var client = await db.Users.FirstAsync(u => u.TelegramId == chatId);
            var master = await db.Users.FindAsync(state.SelectedMasterId);
            var startTime = state.SelectedDateTime!.Value;
            var endTime = startTime.AddMinutes(service!.DurationMinutes);

            var appointment = new Appointment
            {
                ClientId = client.Id,
                MasterId = master!.Id,
                ServiceId = service.Id,
                StartTime = startTime,
                EndTime = endTime,
                Status = "pending"
            };

            db.Appointments.Add(appointment);
            await db.SaveChangesAsync();

            // Повідомлення клієнту
            var message = "<b>✓ Запис створено!</b>\n\n" +
              "<b>Послуга:</b> " + service.Name + "\n" +
              "<b>Майстер:</b> " + master.Name + "\n" +
              "<b>Дата:</b> " + startTime.ToString("dd.MM.yyyy") + "\n" +
              "<b>Час:</b> " + startTime.ToString("HH:mm") + "\n" +
              "<b>Вартість:</b> " + service.Price + " грн\n\n" +
              "<b>Статус:</b> <i>очікує підтвердження майстром</i>";

            await SendMessageWithImageAsync(chatId, "image/created.jpg", message);

            // 📢 СПОВІЩЕННЯ МАЙСТРУ
            await NotifyMasterAboutNewAppointment(appointment, service, client, master);

            _userStates.Remove(chatId);
            Console.WriteLine($"Запис: {client.Name} -> {master.Name}, {service.Name} на {startTime:dd.MM HH:mm}");
        }

        // ==================== СПОВІЩЕННЯ МАЙСТРУ ====================
        private static async Task NotifyMasterAboutNewAppointment(Appointment appointment, Service service, User client, User master)
        {
            try
            {
                // Якщо у майстра є Telegram ID (не 0)
                if (master.TelegramId != 0)
                {
                    var keyboard = new InlineKeyboardMarkup(new[]
                    {
                        new[]
                        {
                            InlineKeyboardButton.WithCallbackData("✅ Підтвердити", $"master_confirm_{appointment.Id}"),
                            InlineKeyboardButton.WithCallbackData("❌ Відхилити", $"master_reject_{appointment.Id}")
                        }
                    });

                    var message = $"📅 *НОВА ЗАПИСЬ!*\n\n" +
                                 $"👤 Клієнт: {client.Name}\n" +
                                 $"💇 Послуга: {service.Name}\n" +
                                 $"💰 Вартість: {service.Price} грн\n" +
                                 $"📅 Дата: {appointment.StartTime:dd.MM.yyyy}\n" +
                                 $"🕐 Час: {appointment.StartTime:HH:mm}\n" +
                                 $"⏱ Тривалість: {service.DurationMinutes} хв\n\n" +
                                 $"Будь ласка, підтвердіть або відхиліть запис:";

                    await _bot.SendTextMessageAsync(master.TelegramId, message,
                        parseMode: ParseMode.Markdown,
                        replyMarkup: keyboard);

                    Console.WriteLine($"📢 Сповіщення надіслано майстру {master.Name}");
                }
                else
                {
                    Console.WriteLine($"⚠️ У майстра {master.Name} не вказано Telegram ID. Сповіщення не надіслано.");
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Помилка при надсиланні сповіщення майстру: {ex.Message}");
            }
        }

        private static async Task ShowMyAppointments(long chatId)
        {
            using var db = new AppDbContext();
            var user = await db.Users
                .Include(u => u.AppointmentsAsClient)
                .ThenInclude(a => a.Service)
                .Include(u => u.AppointmentsAsClient)
                .ThenInclude(a => a.Master)
                .FirstAsync(u => u.TelegramId == chatId);

            var appointments = user.AppointmentsAsClient
                .Where(a => a.StartTime >= DateTime.Today && a.Status != "cancelled")
                .OrderBy(a => a.StartTime)
                .ToList();

            if (!appointments.Any())
            {
                await _bot.SendTextMessageAsync(chatId, "У вас немає активних записів");
                return;
            }

            var message = "";

            foreach (var a in appointments)
            {
                var statusText = a.Status == "confirmed" ? "підтверджено" : a.Status == "completed" ? "виконано" : "очікує";

                message += $"<b>{a.StartTime:dd.MM}</b> <b>о {a.StartTime:HH:mm}</b>\n";
                message += $"<b>Послуга:</b> {a.Service.Name}\n";
                message += $"<b>Майстер:</b> {a.Master.Name}\n";
                message += $"<b>Статус:</b> {statusText}\n";
                message += $"<i>─────────────────────</i>\n\n";
            }

            await SendMessageWithImageAsync(chatId, "image/my_recording.jpg", message);
        }

        private static async Task ShowAbout(long chatId)
        {
            var message = (
                "<b>BeautyFlow</b> — студія краси в самому серці Києва\n\n" +
                "<b>▸▸▸ Наші послуги ◂◂◂</b>\n" +
                "─────────────────────────────\n" +
                "• Чоловічі та жіночі стрижки\n" +
                "• Манікюр та педикюр\n" +
                "• Фарбування та догляд за волоссям\n" +
                "• Ламінування вій та брів\n" +
                "• Косметологічні процедури\n\n" +
                "<b>▸▸▸ Чому ми? ◂◂◂</b>\n" +
                "─────────────────────────────\n" +
                "✓ Досвідчені майстри\n" +
                "✓ Стерильні інструменти\n" +
                "✓ Професійна косметика\n" +
                "✓ Затишна атмосфера\n" +
                "✓ Кава та чай в подарунок\n\n" +
                "<b>▸▸▸ Контакти ◂◂◂</b>\n" +
                "─────────────────────────────\n" +
                "Київ, вул. Хрещатик, 15\n" +
                "Пн-Нд: 10:00 - 21:00\n" +
                "+38 (099) 123-45-67\n" +
                "Instagram: @beautyflow\n\n" +
                "<i>Записуйтесь вже сьогодні!</i>");

            await SendMessageWithImageAsync(chatId, "image/welcome.jpg", message);
        }

        // ==================== ФУНКЦІЇ МАЙСТРА ====================
        private static async Task ShowMasterMenu(long chatId)
        {
            var keyboard = new ReplyKeyboardMarkup(new[]
            {
                new KeyboardButton[] { "📅 Записи до мене" },
                new KeyboardButton[] { "📊 Моя статистика" },
                new KeyboardButton[] { "🏠 Головне меню" }
            })
            {
                ResizeKeyboard = true
            };

            await _bot.SendTextMessageAsync(chatId, "Панель майстра:", replyMarkup: keyboard);
        }

        private static async Task ShowMasterAppointments(long chatId)
        {
            using var db = new AppDbContext();
            var master = await db.Users.FirstAsync(u => u.TelegramId == chatId);

            var appointments = await db.Appointments
                .Include(a => a.Client)
                .Include(a => a.Service)
                .Where(a => a.MasterId == master.Id && a.StartTime >= DateTime.Today && a.Status != "cancelled")
                .OrderBy(a => a.StartTime)
                .ToListAsync();

            if (!appointments.Any())
            {
                await _bot.SendTextMessageAsync(chatId, "Немає активних записів");
                return;
            }

            foreach (var a in appointments)
            {
                var statusText = a.Status == "confirmed" ? "підтверджено" : a.Status == "completed" ? "виконано" : "очікує";
                var statusIcon = a.Status == "confirmed" ? "✓" : a.Status == "completed" ? "✔" : "○";

                var buttons = new List<List<InlineKeyboardButton>>();

                // Показуємо кнопки ТІЛЬКИ якщо статус "pending"
                if (a.Status == "pending")
                {
                    buttons.Add(new List<InlineKeyboardButton>
                    {
                        InlineKeyboardButton.WithCallbackData("✅ Підтвердити", $"master_confirm_{a.Id}"),
                        InlineKeyboardButton.WithCallbackData("❌ Відхилити", $"master_reject_{a.Id}")
                    });
                }
                else if (a.Status == "confirmed" && a.StartTime <= DateTime.Now)
                {
                    buttons.Add(new List<InlineKeyboardButton>
                    {
                        InlineKeyboardButton.WithCallbackData("✔ Завершити", $"master_complete_{a.Id}")
                    });
                }

                var message = $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n" +
                             $"{statusIcon} <b>{a.StartTime:dd.MM}</b> о <b>{a.StartTime:HH:mm}</b>\n" +
                             $"<b>👤 Клієнт:</b> {a.Client.Name}\n" +
                             $"<b>💇 Послуга:</b> {a.Service.Name}\n" +
                             $"<b>💰 Сума:</b> {a.Service.Price} грн\n" +
                             $"<b>📌 Статус:</b> {statusIcon} {statusText}\n" +
                             $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>";

                if (buttons.Any())
                    await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html, replyMarkup: new InlineKeyboardMarkup(buttons));
                else
                    await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html);
            }
        }

        private static async Task ShowMasterStats(long chatId)
        {
            using var db = new AppDbContext();
            var master = await db.Users.FirstAsync(u => u.TelegramId == chatId);

            var today = DateTime.Today;
            var weekAgo = today.AddDays(-7);

            var todayCount = await db.Appointments
                .CountAsync(a => a.MasterId == master.Id && a.StartTime.Date == today && a.Status == "completed");

            var weekCount = await db.Appointments
                .CountAsync(a => a.MasterId == master.Id && a.StartTime >= weekAgo && a.Status == "completed");

            var weekAppointments = await db.Appointments
                .Include(a => a.Service)
                .Where(a => a.MasterId == master.Id && a.StartTime >= weekAgo && a.Status == "completed")
                .ToListAsync();

            var weekRevenue = weekAppointments.Sum(a => a.Service.Price);

            var pendingCount = await db.Appointments
                .CountAsync(a => a.MasterId == master.Id && a.Status == "pending" && a.StartTime > DateTime.Now);

            await _bot.SendTextMessageAsync(chatId,
                $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n" +
                $"<b>      📊 ВАША СТАТИСТИКА</b>\n" +
                $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n" +
                $"<b>📅 Сьогодні:</b> {todayCount} записів\n" +
                $"<b>📆 За тиждень:</b> {weekCount} записів\n" +
                $"<b>💰 Виручка за тиждень:</b> {weekRevenue} грн\n" +
                $"<b>⏳ Очікує підтвердження:</b> {pendingCount}",
                parseMode: ParseMode.Html);
        }

        // ==================== ФУНКЦІЇ АДМІНІСТРАТОРА ====================
        private static async Task ShowAdminMenu(long chatId)
        {
            var keyboard = new ReplyKeyboardMarkup(new[]
            {
                new KeyboardButton[] { "👥 Клієнти", "👨‍🎨 Майстри" },
                new KeyboardButton[] { "📅 Записи", "📊 Статистика" },
                new KeyboardButton[] { "💼 Послуги", "➕ Майстра" },
                new KeyboardButton[] { "🏠 Головне меню" }
            })
            {
                ResizeKeyboard = true
            };

            await _bot.SendTextMessageAsync(chatId, "Панель адміністратора:", replyMarkup: keyboard);
        }

        private static async Task ShowAllClients(long chatId)
        {
            using var db = new AppDbContext();
            var clients = await db.Users.Where(u => u.Role == "client").ToListAsync();

            var message = "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n";
            message += "<b>      👥 СПИСОК КЛІЄНТІВ</b>\n";
            message += "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n";

            foreach (var c in clients)
            {
                var appointmentsCount = await db.Appointments.CountAsync(a => a.ClientId == c.Id);
                message += $"<b>• {c.Name}</b>\n";
                message += $"  📞 Контакт: {c.Phone ?? "не вказано"}\n";
                message += $"  📋 Записів: {appointmentsCount}\n\n";
            }

            await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html);
        }

        private static async Task ShowAllMasters(long chatId)
        {
            using var db = new AppDbContext();
            var masters = await db.Users.Where(u => u.Role == "master").ToListAsync();

            var message = "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n";
            message += "<b>      👨‍🎨 СПИСОК МАЙСТРІВ</b>\n";
            message += "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n";

            foreach (var m in masters)
            {
                var appointmentsCount = await db.Appointments
                    .CountAsync(a => a.MasterId == m.Id && a.Status != "cancelled");

                var completedAppointments = await db.Appointments
                    .Include(a => a.Service)
                    .Where(a => a.MasterId == m.Id && a.Status == "completed")
                    .ToListAsync();

                var revenue = completedAppointments.Sum(a => a.Service.Price);

                message += $"<b>• {m.Name}</b>\n";
                message += $"  📞 Контакт: {m.Phone ?? "не вказано"}\n";
                message += $"  📋 Записів: {appointmentsCount}\n";
                message += $"  💰 Виручка: {revenue} грн\n\n";
            }

            await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html);
        }

        private static async Task ShowAllAppointmentsAdmin(long chatId)
        {
            using var db = new AppDbContext();
            var appointments = await db.Appointments
                .Include(a => a.Client)
                .Include(a => a.Master)
                .Include(a => a.Service)
                .Where(a => a.StartTime >= DateTime.Today)
                .OrderBy(a => a.StartTime)
                .ToListAsync();

            if (!appointments.Any())
            {
                await _bot.SendTextMessageAsync(chatId, "Немає записів");
                return;
            }

            var message = "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n";
            message += "<b>        📅 ВСІ ЗАПИСИ</b>\n";
            message += "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n";

            foreach (var a in appointments)
            {
                var statusIcon = a.Status == "confirmed" ? "✅" : a.Status == "completed" ? "✔️" : a.Status == "cancelled" ? "❌" : "⏳";
                message += $"<b>{statusIcon} {a.StartTime:dd.MM} о {a.StartTime:HH:mm}</b>\n";
                message += $"   👤 Клієнт: {a.Client.Name}\n";
                message += $"   👨‍🎨 Майстер: {a.Master.Name}\n";
                message += $"   💇 Послуга: {a.Service.Name}\n";
                message += $"   📌 Статус: {a.Status}\n\n";
            }

            await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html);
        }

        private static async Task ShowAdminStats(long chatId)
        {
            using var db = new AppDbContext();
            var today = DateTime.Today;
            var weekAgo = today.AddDays(-7);
            var monthAgo = today.AddMonths(-1);

            var todayCount = await db.Appointments.CountAsync(a => a.StartTime.Date == today);
            var weekCount = await db.Appointments.CountAsync(a => a.StartTime >= weekAgo);
            var monthCount = await db.Appointments.CountAsync(a => a.StartTime >= monthAgo);

            var weekCompleted = await db.Appointments
                .Include(a => a.Service)
                .Where(a => a.StartTime >= weekAgo && a.Status == "completed")
                .ToListAsync();

            var weekRevenue = weekCompleted.Sum(a => a.Service.Price);

            var monthCompleted = await db.Appointments
                .Include(a => a.Service)
                .Where(a => a.StartTime >= monthAgo && a.Status == "completed")
                .ToListAsync();

            var monthRevenue = monthCompleted.Sum(a => a.Service.Price);

            var totalClients = await db.Users.CountAsync(u => u.Role == "client");
            var totalMasters = await db.Users.CountAsync(u => u.Role == "master");
            var pendingAppointments = await db.Appointments.CountAsync(a => a.Status == "pending");

            await _bot.SendTextMessageAsync(chatId,
                $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n" +
                $"<b>     📊 ЗАГАЛЬНА СТАТИСТИКА</b>\n" +
                $"<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n" +
                $"<b>📅 Сьогодні:</b> {todayCount} записів\n" +
                $"<b>📆 За тиждень:</b> {weekCount} записів\n" +
                $"<b>📆 За місяць:</b> {monthCount} записів\n\n" +
                $"<b>💰 Виручка за тиждень:</b> {weekRevenue} грн\n" +
                $"<b>💰 Виручка за місяць:</b> {monthRevenue} грн\n\n" +
                $"<b>👥 Клієнтів:</b> {totalClients}\n" +
                $"<b>👨‍🎨 Майстрів:</b> {totalMasters}\n" +
                $"<b>⏳ Очікує підтвердження:</b> {pendingAppointments}",
                parseMode: ParseMode.Html);
        }

        private static async Task ShowManageServices(long chatId)
        {
            using var db = new AppDbContext();
            var services = await db.Services.ToListAsync();

            var message = "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n";
            message += "<b>     💼 УПРАВЛІННЯ ПОСЛУГАМИ</b>\n";
            message += "<b>━━━━━━━━━━━━━━━━━━━━━━━━━━</b>\n\n";

            foreach (var s in services)
            {
                message += $"<b>• {s.Name}</b>\n";
                message += $"  💰 Ціна: {s.Price} грн | ⏱ {s.DurationMinutes} хв\n";
                message += $"  📌 Статус: {(s.IsActive ? "✅ активна" : "❌ неактивна")}\n\n";
            }

            var buttons = new List<List<InlineKeyboardButton>>();
            foreach (var s in services)
            {
                buttons.Add(new List<InlineKeyboardButton>
                {
                    InlineKeyboardButton.WithCallbackData($"🔄 Перемкнути {s.Name}", $"admin_toggle_service_{s.Id}")
                });
            }
            buttons.Add(new List<InlineKeyboardButton>
            {
                InlineKeyboardButton.WithCallbackData("➕ Додати послугу", "admin_add_service")
            });

            await _bot.SendTextMessageAsync(chatId, message, parseMode: ParseMode.Html, replyMarkup: new InlineKeyboardMarkup(buttons));
        }

        private static async Task AddMaster(long chatId)
        {
            _userStates[chatId] = new UserState { Action = "adding_master" };
            await _bot.SendTextMessageAsync(chatId, "Введіть ім'я нового майстра:");
        }

        // ==================== ОБРОБКА КНОПОК ====================
        private static async Task HandleCallback(CallbackQuery callback, CancellationToken ct)
        {
            var chatId = callback.Message!.Chat.Id;
            var data = callback.Data!;

            await _bot.AnswerCallbackQueryAsync(callback.Id);

            if (data.StartsWith("service_"))
            {
                var serviceId = int.Parse(data.Split('_')[1]);

                if (!_userStates.ContainsKey(chatId))
                    _userStates[chatId] = new UserState();

                _userStates[chatId].SelectedServiceId = serviceId;
                await ShowMasters(chatId, serviceId);
            }
            else if (data.StartsWith("master_") && !data.Contains("confirm") && !data.Contains("reject") && !data.Contains("complete"))
            {
                var parts = data.Split('_');
                var masterId = int.Parse(parts[1]);
                var serviceId = int.Parse(parts[2]);

                if (_userStates.TryGetValue(chatId, out var state))
                {
                    state.SelectedMasterId = masterId;
                    state.SelectedServiceId = serviceId;
                    await ShowDateSelection(chatId);
                }
            }
            else if (data.StartsWith("date_"))
            {
                var dateStr = data.Split('_')[1];
                var date = DateTime.Parse(dateStr);

                if (_userStates.TryGetValue(chatId, out var state))
                {
                    state.SelectedDateTime = date;
                    await ShowTimeSelection(chatId);
                }
            }
            else if (data.StartsWith("time_"))
            {
                var timeStr = data.Split('_')[1];
                var time = TimeSpan.Parse(timeStr);

                if (_userStates.TryGetValue(chatId, out var state) && state.SelectedDateTime.HasValue)
                {
                    var finalDateTime = state.SelectedDateTime.Value.Date + time;
                    state.SelectedDateTime = finalDateTime;
                    await CreateAppointment(chatId);
                }
            }
            else if (data.StartsWith("master_confirm_"))
            {
                var appointmentId = int.Parse(data.Split('_')[2]);
                using var db = new AppDbContext();
                var appointment = await db.Appointments
                    .Include(a => a.Client)
                    .Include(a => a.Service)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId);

                if (appointment != null && appointment.Status == "pending")
                {
                    appointment.Status = "confirmed";
                    await db.SaveChangesAsync();

                    // Відправляємо нове повідомлення про підтвердження (без кнопок)
                    await _bot.SendTextMessageAsync(appointment.Client.TelegramId,
                        $"<b>✅ Ваш запис на {appointment.StartTime:dd.MM} о {appointment.StartTime:HH:mm} підтверджено</b>", parseMode:ParseMode.Html);

                    // Редагуємо оригінальне повідомлення майстра, прибираючи кнопки
                    try
                    {
                        await _bot.EditMessageTextAsync(
                            chatId: chatId,
                            messageId: callback.Message.MessageId,
                            text: callback.Message.Text + "\n\n✅ Запис підтверджено",
                            parseMode: ParseMode.Html
                        );
                    }
                    catch { }

                    await _bot.SendTextMessageAsync(chatId, $"<b>✅ Запис #{appointmentId} підтверджено</b>", parseMode:ParseMode.Html);
                    Console.WriteLine($"✅ Запис #{appointmentId} підтверджено майстром");
                }
                else
                {
                    await _bot.SendTextMessageAsync(chatId, $"<b>⏳ Цей запис вже опрацьовано</b>", parseMode: ParseMode.Html);
                }
            }
            else if (data.StartsWith("master_reject_"))
            {
                var appointmentId = int.Parse(data.Split('_')[2]);
                using var db = new AppDbContext();
                var appointment = await db.Appointments
                    .Include(a => a.Client)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId);

                if (appointment != null && appointment.Status == "pending")
                {
                    appointment.Status = "cancelled";
                    await db.SaveChangesAsync();

                    // Відправляємо нове повідомлення про відхилення
                    await _bot.SendTextMessageAsync(appointment.Client.TelegramId,
                        $"<b>❌ Ваш запис на {appointment.StartTime:dd.MM} о {appointment.StartTime:HH:mm} відхилено</b>", parseMode: ParseMode.Html);

                    // Редагуємо оригінальне повідомлення майстра, прибираючи кнопки
                    try
                    {
                        await _bot.EditMessageTextAsync(
                            chatId: chatId,
                            messageId: callback.Message.MessageId,
                            text: callback.Message.Text + "\n\n❌ Запис відхилено",
                            parseMode: ParseMode.Markdown
                        );
                    }
                    catch { }

                    await _bot.SendTextMessageAsync(chatId, $"❌ Запис #{appointmentId} відхилено");
                    Console.WriteLine($"❌ Запис #{appointmentId} відхилено майстром");
                }
                else
                {
                    await _bot.SendTextMessageAsync(chatId, "⏳ Цей запис вже опрацьовано");
                }
            }
            else if (data.StartsWith("master_complete_"))
            {
                var appointmentId = int.Parse(data.Split('_')[2]);
                using var db = new AppDbContext();
                var appointment = await db.Appointments
                    .Include(a => a.Client)
                    .Include(a => a.Service)
                    .FirstOrDefaultAsync(a => a.Id == appointmentId);

                if (appointment != null && appointment.Status == "confirmed")
                {
                    appointment.Status = "completed";
                    await db.SaveChangesAsync();

                    await _bot.SendTextMessageAsync(appointment.Client.TelegramId,
                        $"✔️ Послугу \"{appointment.Service.Name}\" виконано! Дякуємо за візит!");

                    // Редагуємо повідомлення майстра
                    try
                    {
                        await _bot.EditMessageTextAsync(
                            chatId: chatId,
                            messageId: callback.Message.MessageId,
                            text: callback.Message.Text + "\n\n✔️ Запис виконано",
                            parseMode: ParseMode.Markdown
                        );
                    }
                    catch { }

                    await _bot.SendTextMessageAsync(chatId, $"✔️ Запис #{appointmentId} виконано");
                    Console.WriteLine($"✔️ Запис #{appointmentId} виконано");
                }
                else
                {
                    await _bot.SendTextMessageAsync(chatId, "⏳ Цей запис вже опрацьовано");
                }
            }
            else if (data.StartsWith("admin_toggle_service_"))
            {
                var serviceId = int.Parse(data.Split('_')[3]);
                using var db = new AppDbContext();
                var service = await db.Services.FindAsync(serviceId);
                if (service != null)
                {
                    service.IsActive = !service.IsActive;
                    await db.SaveChangesAsync();
                    await _bot.SendTextMessageAsync(chatId, $"✓ Послугу {service.Name} {(service.IsActive ? "активовано" : "деактивовано")}");
                    await ShowManageServices(chatId);
                }
            }
            else if (data == "admin_add_service")
            {
                _userStates[chatId] = new UserState { Action = "adding_service_name" };
                await _bot.SendTextMessageAsync(chatId, "Введіть назву нової послуги:");
            }
        }

        // ==================== УНІВЕРСАЛЬНА ФУНКЦІЯ ДЛЯ ВІДПРАВКИ ПОВІДОМЛЕНЬ З КАРТИНКОЮ ====================
        private static async Task SendMessageWithImageAsync(long chatId, string imagePath, string caption, IReplyMarkup? replyMarkup = null)
        {
            try
            {
                if (System.IO.File.Exists(imagePath))
                {
                    using var stream = System.IO.File.OpenRead(imagePath);
                    var file = new InputFileStream(stream);

                    await _bot.SendPhotoAsync(
                        chatId: chatId,
                        photo: file,
                        caption: caption,
                        replyMarkup: replyMarkup,
                        parseMode: ParseMode.Html
                    );
                }
                else
                {
                    await _bot.SendTextMessageAsync(
                        chatId: chatId,
                        text: caption,
                        replyMarkup: replyMarkup,
                        parseMode: ParseMode.Html
                    );
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Помилка при відправці картинки: {ex.Message}");
                await _bot.SendTextMessageAsync(chatId, caption, replyMarkup: replyMarkup);
            }
        }

        // ==================== ГОЛОВНЕ МЕНЮ ====================
        private static async Task ShowMainMenu(long chatId, string role)
        {
            var buttons = new List<KeyboardButton[]>
            {
                new KeyboardButton[] { "📅 Записатись" },
                new KeyboardButton[] { "📋 Мої записи", "ℹ️ Про студію" }
            };

            if (role == "master")
            {
                buttons.Add(new KeyboardButton[] { "👨‍🎨 Панель майстра" });
            }
            else if (role == "admin")
            {
                buttons.Add(new KeyboardButton[] { "👑 Панель адміністратора" });
            }

            var keyboard = new ReplyKeyboardMarkup(buttons)
            {
                ResizeKeyboard = true
            };

            var caption = "<b>Вітаємо!</b> 💖\n\n" +
              "<b>BeautyFlow</b> — сучасний салон краси,\n" +
              "де стиль, комфорт та професіоналізм\n" +
              "поєднуються в одному місці ✨\n\n" +
              "<b>💇‍♀️ Стрижки та укладки</b>\n" +
              "<b>💅 Манікюр та педикюр</b>\n" +
              "<b>🎨 Фарбування волосся</b>\n" +
              "<b>👁 Догляд за віями та бровами</b>\n" +
              "<b>🧴 Професійний beauty-догляд</b>\n\n" +
              "<i>Оберіть дію нижче</i> 👇";

            await SendMessageWithImageAsync(chatId, "image/welcome.jpg", caption, keyboard);
        }
    }
}