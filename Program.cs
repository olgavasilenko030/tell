using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using System.Data.SQLite;

class Program
{
    private static readonly string connectionString = $"Data Source={AppDomain.CurrentDomain.BaseDirectory}beauty.db;Version=3;";
    private static readonly TelegramBotClient bot = new TelegramBotClient("7806549536:AAHmttWu3lkBdxiX1KoV-G5db2U4RccrTX8");

    // Словари для хранения временных данных пользователя во время записи
    private static Dictionary<long, string> userStep = new(); // На каком этапе пользователь
    private static Dictionary<long, string> selectedService = new(); // Какую услугу выбрал
    private static Dictionary<long, string> selectedDate = new(); // Какую дату ввел

    static async Task Main(string[] args)
    {
        InitDataBase(); // Создаем таблицы в БД при запуске
        using var cts = new CancellationTokenSource();
        // Запуск «прослушки» сообщений от Telegram
        bot.StartReceiving(Update, Error, new ReceiverOptions(), cts.Token);
        Console.WriteLine("Бот запущен. Нажмите Enter для выхода.");
        Console.ReadLine();
    }

    // Настройка таблиц базы данных SQLite
    private static void InitDataBase()
    {
        using var connection = new SQLiteConnection(connectionString);
        connection.Open();
        var cmd = connection.CreateCommand();
        // Таблица для хранения истории всех сообщений (лог)
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS Messages (Id INTEGER PRIMARY KEY AUTOINCREMENT, ChatId TEXT, Text TEXT, Date TEXT);";
        cmd.ExecuteNonQuery();
        // Таблица для хранения итоговых записей на прием
        cmd.CommandText = @"CREATE TABLE IF NOT EXISTS Appointments (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, 
            ChatId TEXT, 
            UserName TEXT, 
            Service TEXT, 
            AppDate TEXT, 
            AppTime TEXT, 
            CreatedAt TEXT);";
        cmd.ExecuteNonQuery();
    }

    static async Task Update(ITelegramBotClient botClient, Update update, CancellationToken token)
    {
        // Игнорируем всё, что не является текстовым сообщением
        if (update.Message is not { } message || message.Text is not { } messageText) return;
        long chatId = message.Chat.Id;

        // Автоматически сохраняем любое входящее сообщение в лог БД
        SaveMessageToDb(chatId, messageText);

        // Настройка главного меню (кнопки внизу экрана)
        var mainMenu = new ReplyKeyboardMarkup(new[] {
            new KeyboardButton[] { "Запись на услугу" },
            new KeyboardButton[] { "Адрес", "Страница в VK" }
        })
        { ResizeKeyboard = true };

        // 1. ОБРАБОТКА КОМАНД МЕНЮ
        if (messageText == "/start" || messageText == "Назад")
        {
            userStep.Remove(chatId);// Сбрасываем прогресс записи, если пользователь вернулся в меню
            await botClient.SendMessage(chatId, "Главное меню:", replyMarkup: mainMenu);
            return;
        }

        if (messageText == "Адрес")
        {
            // Отправляет интерактивную точку на карте
            await botClient.SendVenue(chatId, 60.936539, 76.585223, "Салон красоты 'Сияние'", "г. Нижневартовск, ул. Ленина, 17А");
            return;
        }

        if (messageText == "Страница в VK")
        {
            // Очищаем шаг пользователя, если он был в процессе записи, 
            // чтобы нажатие на ВК не сбило логику вводом данных
            userStep.Remove(chatId);

            var inlineKeyboard = new InlineKeyboardMarkup(new[]
            {
        new []
        {
            // Создаем кнопку-ссылку
            InlineKeyboardButton.WithUrl(
                text: "Перейти в группу ВК",
                url: "https://vk.com/olga_hair_nv")
        }
    });

            await botClient.SendMessage(
                chatId: chatId,
                text: "Нажмите на кнопку ниже, чтобы открыть нашу страницу ВКонтакте. Там вы найдете примеры работ и отзывы клиентов:",
                replyMarkup: inlineKeyboard,
                cancellationToken: token
            );
            return;
        }

        // 2. ЛОГИКА ПОШАГОВОЙ ЗАПИСИ
        // Старт записи: предлагаем услуги
        if (messageText == "Запись на услугу")
        {
            userStep[chatId] = "WAITING_SERVICE";// Ставим метку: "ждем выбора услуги"
            var services = new ReplyKeyboardMarkup(new[] {
                new KeyboardButton[] { "Стрижка", "Окрашивание", "Укладка" },
                new KeyboardButton[] { "Назад" }
            })
            { ResizeKeyboard = true };
            await botClient.SendMessage(chatId, "Выберите услугу:", replyMarkup: services);
            return;
        }

        // Шаг: Выбор услуги -> Ожидание даты
        if (userStep.ContainsKey(chatId) && userStep[chatId] == "WAITING_SERVICE")
        {
            selectedService[chatId] = messageText;// Сохраняем выбор (напр. "Стрижка")
            userStep[chatId] = "WAITING_DATE";// Меняем статус на "ждем дату"
            await botClient.SendMessage(chatId, "Введите дату визита (например, 25.12.2025):", replyMarkup: new ReplyKeyboardRemove());
            return;
        }

        // Шаг: Ввод даты -> Ожидание времени
        if (userStep.ContainsKey(chatId) && userStep[chatId] == "WAITING_DATE")
        {
            selectedDate[chatId] = messageText;// Сохраняем дату
            userStep[chatId] = "WAITING_TIME";// Меняем статус на "ждем время"
            await botClient.SendMessage(chatId, "Укажите желаемое время (например, 14:30):");
            return;
        }

        // Шаг: Ввод времени -> Сохранение в БД
        if (userStep.ContainsKey(chatId) && userStep[chatId] == "WAITING_TIME")
        {
            string service = selectedService[chatId];
            string date = selectedDate[chatId];
            string time = messageText;

            // Записываем данные в таблицу Appointments
            SaveAppointment(chatId, message.From?.FirstName ?? "Клиент", service, date, time);

            userStep.Remove(chatId); //  // Очищаем статус пользователя (он закончил запись)
            await botClient.SendMessage(chatId, $"✅ Запись подтверждена!\n\nУслуга: {service}\nДата: {date}\nВремя: {time}\n\nМы свяжемся с вами для подтверждения.", replyMarkup: mainMenu);
            return;
        }
    }

    private static void SaveMessageToDb(long chatId, string text)
    {
        using var connection = new SQLiteConnection(connectionString);
        connection.Open();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO Messages (ChatId, Text, Date) VALUES (@c, @t, @d)";
        cmd.Parameters.AddWithValue("@c", chatId.ToString());
        cmd.Parameters.AddWithValue("@t", text);
        cmd.Parameters.AddWithValue("@d", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.ExecuteNonQuery();
    }

    private static void SaveAppointment(long chatId, string name, string service, string date, string time)
    {
        using var connection = new SQLiteConnection(connectionString);
        connection.Open();
        var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO Appointments (ChatId, UserName, Service, AppDate, AppTime, CreatedAt) VALUES (@c, @n, @s, @d, @t, @now)";
        cmd.Parameters.AddWithValue("@c", chatId.ToString());
        cmd.Parameters.AddWithValue("@n", name);
        cmd.Parameters.AddWithValue("@s", service);
        cmd.Parameters.AddWithValue("@d", date);
        cmd.Parameters.AddWithValue("@t", time);
        cmd.Parameters.AddWithValue("@now", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
        cmd.ExecuteNonQuery();
    }

    static Task Error(ITelegramBotClient botClient, Exception exception, CancellationToken token) => Task.CompletedTask;
}
