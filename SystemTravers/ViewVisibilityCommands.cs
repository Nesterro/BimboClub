using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace BimboClub
{
    [Transaction(TransactionMode.Manual)]
    public sealed class HideViewAnnotationsCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ViewVisibility.Run(commandData, ref message, "Скрыть аннотации", ViewVisibility.HideAnnotations);
    }

    [Transaction(TransactionMode.Manual)]
    public sealed class HideViewLinksCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData commandData, ref string message, ElementSet elements) =>
            ViewVisibility.Run(commandData, ref message, "Скрыть все связи", ViewVisibility.HideLinks);
    }

    internal static class ViewVisibility
    {
        private static readonly ElementId SectionBoxCategory = new ElementId(BuiltInCategory.OST_SectionBox);

        internal static Result Run(ExternalCommandData commandData, ref string message, string title, Func<View, int> change)
        {
            var document = commandData.Application.ActiveUIDocument?.Document;
            var view = document?.ActiveView;
            if (view == null || view.IsTemplate || !view.AreGraphicsOverridesAllowed()
                || !FilteredElementCollector.IsViewValidForElementIteration(document, view.Id))
            {
                TaskDialog.Show(title, "Откройте вид, на котором Revit разрешает настраивать видимость элементов.");
                return Result.Cancelled;
            }

            try
            {
                int unavailable;
                using (var transaction = new Transaction(document, title))
                {
                    transaction.Start();
                    unavailable = change(view);
                    if (transaction.Commit() != TransactionStatus.Committed)
                    {
                        message = "Revit не сохранил настройки видимости.";
                        return Result.Failed;
                    }
                }

                if (unavailable > 0)
                    TaskDialog.Show(title, $"Revit ограничивает скрытие некоторых элементов на этом виде. Пропущено — {unavailable}.");
                return Result.Succeeded;
            }
            catch (Exception error)
            {
                Logger.LogError(title, error);
                message = error.Message;
                return Result.Failed;
            }
        }

        internal static int HideAnnotations(View view)
        {
            var document = view.Document;
            var template = document.GetElement(view.ViewTemplateId) as View;
            var parameter = new ElementId(BuiltInParameter.VIS_GRAPHICS_ANNOTATION);
            bool templateControlsAnnotations = template != null
                && template.GetTemplateParameterIds().Contains(parameter)
                && !template.GetNonControlledTemplateParameterIds().Contains(parameter);

            var handledCategories = new HashSet<ElementId>();
            if (!templateControlsAnnotations)
            {
                foreach (Category category in document.Settings.Categories)
                {
                    if (!IsAnnotationToHide(category) || !view.CanCategoryBeHidden(category.Id))
                        continue;

                    if (!view.GetCategoryHidden(category.Id))
                        view.SetCategoryHidden(category.Id, true);
                    handledCategories.Add(category.Id);
                }
            }

            // A shared view template may lock category visibility. Individual hiding still
            // applies to this view and keeps the template in place.
            using (var collector = new FilteredElementCollector(document, view.Id))
            {
                return HideInstances(view, collector.WhereElementIsNotElementType()
                    .Where(element => element.Id != view.Id && IsAnnotationToHide(element.Category)
                        && !IsHandled(element.Category, handledCategories)));
            }
        }

        internal static int HideLinks(View view)
        {
            var document = view.Document;
            var classes = new ElementMulticlassFilter(new[]
            {
                typeof(RevitLinkInstance), typeof(ImportInstance), typeof(PointCloudInstance), typeof(ImageInstance)
            });
            var filter = new LogicalOrFilter(classes, new ElementCategoryFilter(BuiltInCategory.OST_Coordination_Model));
            var primaryView = view.GetPrimaryViewId();
            using (var collector = new FilteredElementCollector(document))
            {
                return HideInstances(view, collector.WherePasses(filter).WhereElementIsNotElementType()
                    .Where(element => !element.ViewSpecific || element.OwnerViewId == view.Id || element.OwnerViewId == primaryView)
                    .Where(element => IsLink(document, element)));
            }
        }

        private static bool IsAnnotationToHide(Category category)
        {
            if (category == null || category.CategoryType != CategoryType.Annotation)
                return false;
            for (var parent = category; parent != null; parent = parent.Parent)
            {
                if (parent.Id == SectionBoxCategory)
                    return false;
            }
            return true;
        }

        private static bool IsHandled(Category category, HashSet<ElementId> handled)
        {
            for (var parent = category; parent != null; parent = parent.Parent)
            {
                if (handled.Contains(parent.Id))
                    return true;
            }
            return false;
        }

        private static bool IsLink(Document document, Element element)
        {
            if (element is ImportInstance cad)
                return cad.IsLinked;
            if (element is ImageInstance image)
                return (document.GetElement(image.GetTypeId()) as ImageType)?.Source == ImageTypeSource.Link;
            return true;
        }

        private static int HideInstances(View view, IEnumerable<Element> elements)
        {
            var ids = new List<ElementId>();
            int unavailable = 0;
            foreach (var element in elements)
            {
                if (element.IsHidden(view))
                    continue;
                if (element.CanBeHidden(view))
                    ids.Add(element.Id);
                else
                    unavailable++;
            }
            if (ids.Count > 0)
                view.HideElements(ids);
            return unavailable;
        }
    }
}
