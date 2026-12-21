namespace Game.Core.GM_Task;

internal readonly record struct TaskProgressView(TaskDefinition Task, long Period, long Cycle,
    int Day, long Progress, int State, int OpenDay = 0);
