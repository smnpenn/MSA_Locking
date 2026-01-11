using System;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Entities;

[Table("roomlocks")]
public class RoomLock
{
    [Key]
    [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
    [Column("id")]
    public long Id { get; set; }

    [Column("roomid")]
    public long RoomId { get; set; }

    [Column("bookingid")]
    public long BookingId { get; set; }

    [Column("start")]
    public DateTime Start { get; set; }

    [Column("finish")]
    public DateTime Finish { get; set; }

    [Column("createdat")]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}