// Arayüz katmanındaki ortak ad alanları.
// Not 1: WPF projelerinde ImplicitUsings "System.Net.Http" ve "System.IO" içermez.
// Not 2: UseWindowsForms açık olduğu için Application/UserControl/MessageBox gibi türler çakışır;
//        WPF türleri burada sabitlenir, WinForms yalnızca tepsi simgesinde tam adıyla kullanılır.
global using System.IO;
global using System.Net.Http;
global using System.Windows;
global using System.Windows.Controls;
global using Application = System.Windows.Application;
global using Binding = System.Windows.Data.Binding;
global using Brush = System.Windows.Media.Brush;
global using Brushes = System.Windows.Media.Brushes;
global using CheckBox = System.Windows.Controls.CheckBox;
global using Image = System.Windows.Controls.Image;
global using ListBox = System.Windows.Controls.ListBox;
global using MessageBox = System.Windows.MessageBox;
global using RadioButton = System.Windows.Controls.RadioButton;
global using UserControl = System.Windows.Controls.UserControl;
