using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MessageBox = System.Windows.Forms.MessageBox;

namespace ClassLibrary1
{
    [Transaction(TransactionMode.Manual)]
    public class Class2 : IExternalCommand
    {
        private const string SharedParamGroupName = "PositionData";

        private static readonly string[] ParameterNames = new string[]
        {
            "ElementID",
            "Position_X1",
            "Position_Y1",
            "Position_Z1",
            "Position_X2",
            "Position_Y2",
            "Position_Z2"
        };

        // ==========================================
        // MAIN FUNCTION
        // ==========================================
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements)
        {
            UIDocument uidoc = commandData.Application.ActiveUIDocument;
            if (uidoc == null)
            {
                MessageBox.Show("Vui lòng mở một dự án Revit trước khi chạy lệnh!");
                return Result.Cancelled;
            }

            Document doc = uidoc.Document;
            Autodesk.Revit.ApplicationServices.Application app = commandData.Application.Application;

            try
            {
                // Danh sách Category mặc định nếu người dùng chưa chọn đối tượng nào
                IList<BuiltInCategory> defaultCategories = new List<BuiltInCategory>
                {
                    BuiltInCategory.OST_StructuralFraming,
                    BuiltInCategory.OST_Walls,
                    BuiltInCategory.OST_StructuralColumns,
                    BuiltInCategory.OST_Columns
                };

                // Nếu đang chọn đối tượng -> xử lý các đối tượng đang chọn (giống khi quét chọn trên 3D)
                // Ngược lại -> tự động lấy toàn bộ Dầm, Tường, Cột trong mô hình
                List<Element> targetElements;
                ICollection<ElementId> selectedIds = uidoc.Selection.GetElementIds();
                if (selectedIds != null && selectedIds.Count > 0)
                {
                    targetElements = selectedIds
                        .Select(id => doc.GetElement(id))
                        .Where(e => e != null)
                        .ToList();
                }
                else
                {
                    ElementMulticategoryFilter multiCatFilter = new ElementMulticategoryFilter(defaultCategories);
                    targetElements = new FilteredElementCollector(doc)
                        .WherePasses(multiCatFilter)
                        .WhereElementIsNotElementType()
                        .ToElements()
                        .ToList();
                }

                if (targetElements.Count == 0)
                {
                    MessageBox.Show("Không tìm thấy đối tượng nào để hiển thị và ghi dữ liệu!");
                    return Result.Cancelled;
                }

                // Tập Category để gắn 7 trường dữ liệu Text (Shared Parameters)
                CategorySet catSet = app.Create.NewCategorySet();
                foreach (BuiltInCategory bic in defaultCategories)
                {
                    Category cat = doc.Settings.Categories.get_Item(bic);
                    if (cat != null && cat.AllowsBoundParameters && !catSet.Contains(cat))
                    {
                        catSet.Insert(cat);
                    }
                }
                foreach (Element elem in targetElements)
                {
                    if (elem.Category != null && elem.Category.AllowsBoundParameters && !catSet.Contains(elem.Category))
                    {
                        catSet.Insert(elem.Category);
                    }
                }

                StringBuilder sb = new StringBuilder();

                using (Transaction tx = new Transaction(doc, "Tạo và ghi trường dữ liệu vị trí"))
                {
                    tx.Start();

                    // 1. Tạo & gắn 7 trường dữ liệu Text (Shared Parameters) vào bảng Properties
                    if (!catSet.IsEmpty)
                    {
                        EnsureSharedParameters(doc, app, catSet);
                        doc.Regenerate();
                    }

                    // 2. Ghi giá trị vào từng đối tượng và đưa ra chuỗi hiển thị trong MessageBox
                    foreach (Element elem in targetElements)
                    {
                        string catName = elem.Category != null ? elem.Category.Name : elem.GetType().Name;
                        string elemIdStr = elem.Id.Value.ToString();

                        SetTextParameter(elem, "ElementID", elemIdStr);
                        sb.AppendLine($"Đây là đối tượng {catName} | ElementID: {elemIdStr}");

                        if (TryGetElementEndpoints(elem, out XYZ p1, out XYZ p2))
                        {
                            string x1 = FormatCoordMm(p1.X);
                            string y1 = FormatCoordMm(p1.Y);
                            string z1 = FormatCoordMm(p1.Z);
                            string x2 = FormatCoordMm(p2.X);
                            string y2 = FormatCoordMm(p2.Y);
                            string z2 = FormatCoordMm(p2.Z);

                            SetTextParameter(elem, "Position_X1", x1);
                            SetTextParameter(elem, "Position_Y1", y1);
                            SetTextParameter(elem, "Position_Z1", z1);
                            SetTextParameter(elem, "Position_X2", x2);
                            SetTextParameter(elem, "Position_Y2", y2);
                            SetTextParameter(elem, "Position_Z2", z2);

                            sb.AppendLine($"  Position_X1: {x1}, Position_Y1: {y1}, Position_Z1: {z1}");
                            sb.AppendLine($"  Position_X2: {x2}, Position_Y2: {y2}, Position_Z2: {z2}");
                        }
                    }

                    tx.Commit();
                }

                // Hiển thị toàn bộ kết quả trong hộp thoại MessageBox
                MessageBox.Show(sb.ToString(), "Thông tin ElementID & Position (mm)");
                return Result.Succeeded;
            }
            catch (Autodesk.Revit.Exceptions.OperationCanceledException)
            {
                return Result.Cancelled;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                MessageBox.Show("Lỗi: " + ex.Message);
                return Result.Failed;
            }
        }

        private void EnsureSharedParameters(
            Document doc,
            Autodesk.Revit.ApplicationServices.Application app,
            CategorySet catSet)
        {
            string originalSharedParamFile = app.SharedParametersFilename;
            bool switchedFile = false;

            try
            {
                DefinitionFile defFile = null;
                if (!string.IsNullOrEmpty(originalSharedParamFile) && File.Exists(originalSharedParamFile))
                {
                    defFile = app.OpenSharedParameterFile();
                }

                if (defFile == null)
                {
                    string fallbackPath = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                        "LAB_17_11_2026_SharedParameters.txt");

                    if (!File.Exists(fallbackPath))
                    {
                        File.WriteAllText(fallbackPath, string.Empty);
                    }

                    app.SharedParametersFilename = fallbackPath;
                    switchedFile = true;
                    defFile = app.OpenSharedParameterFile();
                }

                if (defFile == null)
                {
                    throw new InvalidOperationException("Không thể mở hoặc tạo file Shared Parameters.");
                }

                DefinitionGroup group = defFile.Groups.get_Item(SharedParamGroupName)
                    ?? defFile.Groups.Create(SharedParamGroupName);

                BindingMap bindingMap = doc.ParameterBindings;
                Dictionary<string, Definition> existingDefs = new Dictionary<string, Definition>();
                Dictionary<string, ElementBinding> existingBindings = new Dictionary<string, ElementBinding>();

                DefinitionBindingMapIterator iter = bindingMap.ForwardIterator();
                iter.Reset();
                while (iter.MoveNext())
                {
                    Definition existingDef = iter.Key;
                    ElementBinding existingBinding = iter.Current as ElementBinding;
                    if (existingDef != null && existingBinding != null && !existingDefs.ContainsKey(existingDef.Name))
                    {
                        existingDefs[existingDef.Name] = existingDef;
                        existingBindings[existingDef.Name] = existingBinding;
                    }
                }

                foreach (string paramName in ParameterNames)
                {
                    if (existingDefs.TryGetValue(paramName, out Definition boundDef))
                    {
                        ElementBinding currentBinding = existingBindings[paramName];
                        CategorySet mergedCats = app.Create.NewCategorySet();
                        bool needsUpdate = false;

                        foreach (Category c in currentBinding.Categories)
                        {
                            mergedCats.Insert(c);
                        }
                        foreach (Category c in catSet)
                        {
                            if (!mergedCats.Contains(c))
                            {
                                mergedCats.Insert(c);
                                needsUpdate = true;
                            }
                        }

                        if (needsUpdate)
                        {
                            InstanceBinding newBinding = app.Create.NewInstanceBinding(mergedCats);
                            bindingMap.ReInsert(boundDef, newBinding, GroupTypeId.Text);
                        }
                    }
                    else
                    {
                        Definition def = group.Definitions.get_Item(paramName);
                        if (def == null)
                        {
                            ExternalDefinitionCreationOptions options = new ExternalDefinitionCreationOptions(
                                paramName,
                                SpecTypeId.String.Text)
                            {
                                UserModifiable = true,
                                Visible = true
                            };
                            def = group.Definitions.Create(options);
                        }

                        InstanceBinding binding = app.Create.NewInstanceBinding(catSet);
                        bindingMap.Insert(def, binding, GroupTypeId.Text);
                    }
                }
            }
            finally
            {
                if (switchedFile && !string.IsNullOrEmpty(originalSharedParamFile) && File.Exists(originalSharedParamFile))
                {
                    app.SharedParametersFilename = originalSharedParamFile;
                }
            }
        }

        private bool TryGetElementEndpoints(Element elem, out XYZ p1, out XYZ p2)
        {
            p1 = null;
            p2 = null;

            // 1. Dầm, Tường, Cột nghiêng (LocationCurve)
            if (elem.Location is LocationCurve locCurve && locCurve.Curve != null)
            {
                p1 = locCurve.Curve.GetEndPoint(0);
                p2 = locCurve.Curve.GetEndPoint(1);
                return true;
            }

            // 2. Cột thẳng đứng, Cửa... (LocationPoint + BoundingBox lấy cao độ Z1, Z2)
            if (elem.Location is LocationPoint locPoint)
            {
                XYZ pt = locPoint.Point;
                BoundingBoxXYZ bb = elem.get_BoundingBox(null);
                if (bb != null)
                {
                    p1 = new XYZ(pt.X, pt.Y, bb.Min.Z);
                    p2 = new XYZ(pt.X, pt.Y, bb.Max.Z);
                }
                else
                {
                    p1 = pt;
                    p2 = pt;
                }
                return true;
            }

            return false;
        }

        private string FormatCoordMm(double feetValue)
        {
            double mmValue = UnitUtils.ConvertFromInternalUnits(feetValue, UnitTypeId.Millimeters);
            return Math.Round(mmValue, 2).ToString("F2", CultureInfo.InvariantCulture);
        }

        private void SetTextParameter(Element elem, string paramName, string value)
        {
            Parameter param = elem.LookupParameter(paramName);
            if (param != null && !param.IsReadOnly && param.StorageType == StorageType.String)
            {
                param.Set(value);
            }
        }
    }
}
