using System;
using System.IO;
using System.Linq;

namespace GenDbClass
{
    class Program
    {
        static void Main(string[] args)
        {
            string rootPath = Path.GetFullPath(
                Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string directoryPath = Path.Combine(rootPath, "GameServer", "Configs", "Csvs");
            string sharedPath = Path.Combine(rootPath, "GameServer", "Configs", "Shared");
            string outputPath = Path.Combine(rootPath, "GameServer", "src", "Game", "Datas", "Excels");

            Directory.CreateDirectory(outputPath);

            string[] files = Directory
                .GetFiles(directoryPath, "*.csv", SearchOption.AllDirectories)
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            Console.WriteLine($"CSV目录: {directoryPath}");
            Console.WriteLine($"输出目录: {outputPath}");

            foreach (string file in files)
            {
                // Luban owns shared models. TrapGrid still uses the server CSV for layout.
                string name = Path.GetFileNameWithoutExtension(file);
                if (!name.Equals("TrapGrid", StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(Path.Combine(sharedPath, name.ToLowerInvariant() + ".json")))
                    continue;

                Console.WriteLine(file);
                CreatConfigUitl.CreatConfigFile(file, outputPath);
            }
        }
    }
}
