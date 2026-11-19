using System;

namespace Game.Datas.DBEntities
{
    [SqlSugar.SugarTable("player_stage_battle")]
    public sealed class Player_stage_battle
    {
        public long battle_id { get; set; }
        public long player_id { get; set; }
        public int stage_id { get; set; }
        public byte status { get; set; }
        public byte battle_result { get; set; }
        public ushort highest_wave { get; set; }
        public int stamina_item_id { get; set; }
        public uint stamina_cost { get; set; }
        public string reward_json { get; set; }
        public DateTime started_at { get; set; }
        public DateTime? settled_at { get; set; }
        public DateTime expires_at { get; set; }
    }
}
