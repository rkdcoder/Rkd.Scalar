using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace Rkd.Scalar.Infrastructure
{
    /// <summary>
    /// Completes <see cref="RkdScalarBuilder.WithJsonNaming"/> for models bound from the form or the query string.
    /// </summary>
    /// <remarks>
    /// <c>WithJsonNaming</c> names validation errors with the JSON names (<c>SystemTextJsonValidationMetadataProvider</c>),
    /// so validation looks a property up as <c>unit_price</c>. A <c>[FromBody]</c> model has no model state entries per
    /// property, but the form and query string binders write one per property under the C# name (<c>UnitPrice</c>).
    /// Validation never reaches that entry: it stays <see cref="ModelValidationState.Unvalidated"/>,
    /// <c>ModelState.IsValid</c> is false and <c>[ApiController]</c> answered 400 <c>VALIDATION_ERROR</c> with empty
    /// <c>errors</c>, for every request, as soon as the model had a property whose JSON name differs from its C# name
    /// (<c>[FromForm]</c> with <c>IFormFile</c> uploads is the usual case). Explicit names (<c>[FromQuery(Name =
    /// "page_size")]</c>) were not affected, because then both sides use the same key.
    /// <para>
    /// Validation did run for those properties, under the JSON name, and its errors are kept there (and answered as
    /// before). This filter only marks valid the left-over entries without errors whose name the naming policy changes,
    /// before the <c>[ApiController]</c> check (order -2000). Binding errors (<c>"abc"</c> for a number) are errors on
    /// the entry itself and are never touched.
    /// </para>
    /// </remarks>
    internal sealed class JsonNamedValidationFilter(JsonNamingPolicy namingPolicy) : IActionFilter, IOrderedFilter
    {
        public int Order => -2050;

        public void OnActionExecuting(ActionExecutingContext context)
        {
            List<string>? leftOver = null;

            foreach (var (key, entry) in context.ModelState)
            {
                if (entry is { ValidationState: ModelValidationState.Unvalidated, Errors.Count: 0 } && IsRenamed(key))
                    (leftOver ??= []).Add(key);
            }

            if (leftOver is null)
                return;

            foreach (var key in leftOver)
                context.ModelState.MarkFieldValid(key);
        }

        public void OnActionExecuted(ActionExecutedContext context)
        {
        }

        /// <summary><c>Items[0].UnitPrice</c>: the property is the last segment, without the index.</summary>
        internal bool IsRenamed(string key)
        {
            var name = key[(key.LastIndexOf('.') + 1)..];
            var index = name.IndexOf('[');

            if (index >= 0)
                name = name[..index];

            return name.Length > 0 && !string.Equals(namingPolicy.ConvertName(name), name, StringComparison.Ordinal);
        }
    }
}
