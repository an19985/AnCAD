using System.IO;
using System.Windows;
using System.Windows.Controls;
using ACadSharp;
using AnCad.Model;
using Microsoft.Win32;
using CadDocument = AnCad.Model.CadDocument;

namespace AnCad.Dialogs;

public partial class SaveAsVersionDialog : Window
{
    sealed record VerItem(string Label, ACadVersion Version, bool SupportsDwg)
    {
        public override string ToString() => Label;
    }

    static readonly VerItem[] Versions =
    {
        new("AutoCAD 2018 / 2024 (AC1032)", ACadVersion.AC1032, true),
        new("AutoCAD 2013 (AC1027)", ACadVersion.AC1027, true),
        new("AutoCAD 2010 (AC1024)", ACadVersion.AC1024, true),
        new("AutoCAD 2007 (AC1021)", ACadVersion.AC1021, true),
        new("AutoCAD 2004 (AC1018)", ACadVersion.AC1018, true),
        new("AutoCAD 2000 (AC1015)", ACadVersion.AC1015, true),
        new("AutoCAD R14 (AC1014)", ACadVersion.AC1014, true),
        new("AutoCAD R12 (AC1009 — chỉ DXF)", ACadVersion.AC1009, false)
    };

    readonly CadDocument _doc;
    public string SelectedPath { get; private set; }
    public ACadVersion SelectedVersion { get; private set; }

    public SaveAsVersionDialog(CadDocument doc)
    {
        InitializeComponent();
        _doc = doc;
        CbFormat.SelectedIndex = doc.OriginalIsDwg ? 0 : 1;
        PopulateVersions();
    }

    void PopulateVersions()
    {
        if (CbVersion == null) return;
        bool isDwg = CbFormat.SelectedIndex == 0;
        CbVersion.Items.Clear();
        VerItem match = null;
        foreach (var v in Versions)
        {
            if (isDwg && !v.SupportsDwg) continue;
            CbVersion.Items.Add(v);
            if (v.Version == _doc.OriginalVersion) match = v;
        }
        CbVersion.SelectedItem = match ?? CbVersion.Items[1];
    }

    void OnFormatChanged(object sender, SelectionChangedEventArgs e) => PopulateVersions();

    void OnSaveClick(object sender, RoutedEventArgs e)
    {
        bool isDwg = CbFormat.SelectedIndex == 0;
        var ver = (CbVersion.SelectedItem as VerItem)?.Version ?? ACadVersion.AC1027;
        string ext = isDwg ? ".dwg" : ".dxf";

        var sfd = new SaveFileDialog
        {
            Title = $"Lưu bản vẽ ({(isDwg ? "DWG" : "DXF")} - {ver})",
            Filter = isDwg ? "AutoCAD Drawing (*.dwg)|*.dwg" : "AutoCAD DXF (*.dxf)|*.dxf",
            FileName = Path.GetFileNameWithoutExtension(_doc.Name) + ext
        };
        if (sfd.ShowDialog(this) != true) return;

        SelectedPath = sfd.FileName;
        SelectedVersion = ver;
        DialogResult = true;
        Close();
    }
}
