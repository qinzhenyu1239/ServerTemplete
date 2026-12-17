using Framework.Core.Utils;
using Game.Core.GM_Task;
using Game.Datas.Excels;

namespace GameServerTests.Tasks;

internal static class TaskTestConfiguration
{
    // Fixed-period fixtures are independent of recurring activity configuration.
    internal static TaskConfiguration Fixed() => TaskConfiguration.Build(
        ExcelUtils.GetConfigDatas<Activity>("Activity").Where(row => string.IsNullOrWhiteSpace(row.Activity_Cycle) || row.Activity_Cycle == "0").ToArray(),
        ExcelUtils.GetConfigDatas<Activity_Data>("Activity_Data"),
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        ExcelUtils.GetConfigDatas<Mission>("Mission"));

    internal static TaskConfiguration Daily() => TaskConfiguration.Build(
        new[] { new Activity
        {
            ID = "3", Activity_ID = "1", Activity_Group = "102", Activity_Priority = "1", Activity_DataID = "3", Activity_Cycle = "1",
            Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }},
        new[] { new Activity_Data { Activity_DataID = "3", Day_Task_IDS = "1008", Reward_Grades = "8" }},
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        new[] { new Mission { ID = "1008", Task_Type = "15", task_value = "1", reward_item = "10099,25" }});

    internal static TaskConfiguration Stamina() => TaskConfiguration.Build(
        new[] { new Activity
        {
            ID = "3", Activity_ID = "1", Activity_Group = "102", Activity_Priority = "1", Activity_DataID = "3", Activity_Cycle = "1",
            Activity_Switch = "1", Activity_OpenSever = "0", Activity_OpenLevel = "1"
        }},
        new[] { new Activity_Data { Activity_DataID = "3", Day_Task_IDS = "1013", Reward_Grades = "8" }},
        ExcelUtils.GetConfigDatas<SevenIntegral>("SevenIntegral"),
        new[] {
            new Mission { ID = "1013", Task_Type = "20", task_value = "60", reward_item = "10099,10" },
            new Mission { ID = "20037", Task_Type = "20", task_value = "100", reward_item = "10029,100", Type = "1" }
        });
}
