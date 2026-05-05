using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

class Program
{
    private static HashSet<string> blacklist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private const string BlacklistFile = "blacklist.txt";

    static void Main()
    {
        LoadBlacklist();

        int port = 8888;
        string ip = "127.0.0.1";

        TcpListener listener = new TcpListener(IPAddress.Parse(ip), port);
        listener.Start();

        Console.WriteLine($"Proxy запущен на {ip}:{port}");
        Console.WriteLine($"Чёрный список загружен: {blacklist.Count} записей");

        while (true)
        {
            TcpClient client = listener.AcceptTcpClient();
            Thread t = new Thread(() => HandleClient(client));
            t.Start();
        }
    }

    static void LoadBlacklist()
    {
        blacklist.Clear();
        try
        {
            if (File.Exists(BlacklistFile))
            {
                foreach (string line in File.ReadAllLines(BlacklistFile))
                {
                    string trimmed = line.Trim();
                    if (!string.IsNullOrEmpty(trimmed) && !trimmed.StartsWith("#"))
                    {
                        blacklist.Add(trimmed);
                    }
                }
            }
            else
            {
                File.WriteAllText(BlacklistFile, "# Blacklist - пиши домены по одному на строку\n" +
                    "example.com\n" +
                    "live.legendy.by\n" +
                    "facebook.com\n");

                Console.WriteLine($"Создан файл {BlacklistFile}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка загрузки blacklist: {ex.Message}");
        }
    }

    // Проверка, заблокирован ли сайт
    static bool IsBlocked(string target)
    {
        if (string.IsNullOrEmpty(target)) return false;

        try
        {
            Uri uri = new Uri(target);
            string host = uri.Host.ToLower();

            // Проверяем точное совпадение
            if (blacklist.Contains(host) || blacklist.Contains(target))
                return true;

            // Проверяем поддомены (например, block example.com → блокирует test.example.com)
            foreach (string blocked in blacklist)
            {
                if (host.EndsWith(blocked.ToLower()) || host.EndsWith("." + blocked.ToLower()))
                    return true;
            }
        }
        catch
        {
            // Если не получилось распарсить URL — простая проверка
            string lowerTarget = target.ToLower();
            foreach (string blocked in blacklist)
            {
                if (lowerTarget.Contains(blocked.ToLower()))
                    return true;
            }
        }

        return false;
    }

    // Страница, которую увидит пользователь при блокировке
    static void SendBlockedPage(NetworkStream stream, string url)
    {
        string html = "<html><head><meta charset='utf-8'><title>Доступ запрещён</title></head>" +
                      "<body style='font-family:Arial;text-align:center;padding:50px;'>" +
                      "<h1>🚫 Доступ запрещён</h1>" +
                      $"<p>Сайт <b>{url}</b> заблокирован.</p>" +
                      "</body></html>";

        string response = "HTTP/1.1 403 Forbidden\r\n" +
                          "Content-Type: text/html; charset=utf-8\r\n" +
                          $"Content-Length: {Encoding.UTF8.GetByteCount(html)}\r\n" +
                          "Connection: close\r\n\r\n" + html;

        byte[] data = Encoding.UTF8.GetBytes(response);
        stream.Write(data, 0, data.Length);
    }

    static void HandleClient(TcpClient client)
    {
        try
        {
            using (NetworkStream clientStream = client.GetStream())
            using (StreamReader reader = new StreamReader(clientStream, Encoding.ASCII))
            {
                string requestLine = reader.ReadLine();
                if (string.IsNullOrEmpty(requestLine)) return;

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 3) return;

                string method = parts[0];
                string target = parts[1];

                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {requestLine}");

                // Проверка на блокировку
                if (IsBlocked(target))
                {
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] BLOCKED: {target}");
                    SendBlockedPage(clientStream, target);
                    return;
                }

                // HTTPS (CONNECT)
                if (method == "CONNECT")
                {
                    string ok = "HTTP/1.1 200 Connection Established\r\n\r\n";
                    byte[] data = Encoding.ASCII.GetBytes(ok);
                    clientStream.Write(data, 0, data.Length);
                    return;
                }

                // Обычный HTTP
                Uri uri = new Uri(target);
                string host = uri.Host;
                int port = uri.Port == -1 ? 80 : uri.Port;
                string path = string.IsNullOrEmpty(uri.PathAndQuery) ? "/" : uri.PathAndQuery;

                using (TcpClient server = new TcpClient(host, port))
                using (NetworkStream serverStream = server.GetStream())
                using (StreamWriter writer = new StreamWriter(serverStream, Encoding.ASCII) { AutoFlush = true })
                {
                    writer.WriteLine($"{method} {path} HTTP/1.1");

                    string line;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine()))
                        writer.WriteLine(line);

                    writer.WriteLine();

                    Forward(serverStream, clientStream, target);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Ошибка: {ex.Message}");
        }
        finally
        {
            client.Close();
        }
    }

    static void Forward(NetworkStream fromServer, NetworkStream toClient, string url)
    {
        byte[] buffer = new byte[8192];
        int bytesRead;
        bool first = true;
        int status = 0;

        while ((bytesRead = fromServer.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (first)
            {
                string text = Encoding.ASCII.GetString(buffer, 0, Math.Min(300, bytesRead));
                if (text.Contains("HTTP/"))
                {
                    string[] parts = text.Split(' ');
                    if (parts.Length >= 2)
                        int.TryParse(parts[1], out status);
                }
                Console.WriteLine($"URL: {url} | Ответ: {status}");
                first = false;
            }

            toClient.Write(buffer, 0, bytesRead);
        }
    }
}