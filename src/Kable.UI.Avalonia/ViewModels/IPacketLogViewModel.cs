using System.Collections.ObjectModel;
using System.ComponentModel;

namespace Kable.UI.Avalonia.ViewModels;

public interface IPacketLogViewModel : INotifyPropertyChanged
{
    ObservableCollection<PacketDisplayModel> Packets { get; }
    PacketDisplayModel? SelectedPacket { get; set; }
}
