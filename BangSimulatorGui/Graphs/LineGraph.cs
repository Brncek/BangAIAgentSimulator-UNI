using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ScottPlot;
using ScottPlot.WPF;

namespace BangSimulatorGui.Graphs
{
    public class LineGraph : StackPanel, ISavableGraph
    {
        private string saveName;
        private Plot savePlot;

        public LineGraph(string name, float[] nums, string saveName, int width = 600, int height = 300)
        {
            this.saveName = saveName;

            var plot = new WpfPlot()
            {
                Height = height,
                Width = width,
                Margin = new Thickness(5)
            };

            savePlot = plot.Plot;

            plot.Plot.Title(name);

            plot.Plot.Add.Signal(nums);

            var border = new Border
            {
                Margin = new Thickness(10),
                Child = plot
            };

            this.Children.Add(border);

            Button saveBtn = new Button()
            {
                Margin = new Thickness(5, 0, 15, 5),
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right
            };
            saveBtn.Content = "Save chart";

            saveBtn.Click += (_, _) =>
            {
                var dialog = new SaveFileDialog
                {
                    Title = "Save Chart",
                    Filter = "PNG Image (*.png)|*.png",
                    DefaultExt = ".png",
                    AddExtension = true,
                    FileName = "chart.png"
                };

                if (dialog.ShowDialog() == true)
                {
                    string filePath = dialog.FileName;

                    plot.Plot.SavePng(filePath, 1200, 900);
                }
            };

            this.Children.Add(saveBtn);
        }

        public void Save(string paht)
        {
            var savePath = Path.Combine(paht, $"{saveName}.png");

            savePlot.SavePng(savePath, 1200, 900);
        }
    }

    
}
