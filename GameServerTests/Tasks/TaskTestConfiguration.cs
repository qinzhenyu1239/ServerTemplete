using Framework.Core.Utils;
using Game.Core.GM_Task;
using Game.Datas.Excels;

namespace GameServerTests.Tasks;

internal static class TaskTestConfiguration
{
    // The newly exported periodic activities reference task rows that are still being authored.
    internal static TaskConfiguration Fixed() => TaskConfiguration.Build(
        ExcelUtils.GetConfigDatas<Activity>("Activity").Where(row => string.IsNullOrWhiteSpace(row.Activity_Cycle) || row.Activity_Cycle == "0").ToArray(),
        ExcelUtils.GetConfigDatas<Activity_Data>("Activity_Data"),
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        ExcelUtils.GetConfigDatas<GameTask>("Task"));

    internal static TaskConfiguration Daily() => TaskConfiguration.Build(
        new[] { new Activity
        {
            ID = "3", Activity_ID = "102", Activity_DataID = "3", Activity_Cycle = "1",
            Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }},
        new[] { new Activity_Data { Activity_DataID = "3", Day_Task_IDS = "1008", Reward_Grades = "8" }},
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        new[] { new GameTask { ID = "1008", Task_Type = "15", task_value = "1", reward_item = "10099,25" }});

    internal static TaskConfiguration Stamina() => TaskConfiguration.Build(
        new[] { new Activity
        {
            ID = "3", Activity_ID = "102", Activity_DataID = "3", Activity_Cycle = "1",
            Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }},
        new[] { new Activity_Data { Activity_DataID = "3", Day_Task_IDS = "1013", Reward_Grades = "8" }},
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        new[] {
            new GameTask { ID = "1013", Task_Type = "20", task_value = "60", reward_item = "10099,10" },
            new GameTask { ID = "20037", Task_Type = "20", task_value = "100", reward_item = "10029,100", Type = "1" }
        });
}
