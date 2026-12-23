namespace Game.Datas.Excels;

[System.Serializable]
public class Guide_Flow
{
    public string ID;
    public string Task_Set;
    public string Step_ID;
    public string Trigger_Type;
    public string Trigger_Param;
    public string Next_Step_ID;
    public string IsOver;
    public string IsSkip;
}