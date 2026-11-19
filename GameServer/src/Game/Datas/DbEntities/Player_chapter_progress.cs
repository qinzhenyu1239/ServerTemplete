using System;

namespace Game.Datas.DBEntities
{
    [SqlSugar.SugarTable("player_chapter_progress")]
    public sealed class Player_chapter_progress
    {
        public long player_id { get; set; }
        public int stage_id { get; set; }
        public ushort highest_wave { get; set; }
        public DateTime? cleared_at { get; set; }
        public DateTime updated_at { get; set; }
    }
}
