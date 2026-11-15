using System;
using System.Linq;
using System.Net.Mail;
using Newtonsoft.Json.Linq;
using SSCMS.Models;

namespace SSCMS.Core.Utils
{
    public static class LongxinInquiryValidator
    {
        public static (FormData Data, string Error) Validate(Form form, FormData input)
        {
            if (!Guid.TryParse(input.Get<string>("RequestId"), out _))
                return (null, "Invalid request. Please reload the page.");
            if (!string.IsNullOrWhiteSpace(input.Get<string>("Website")))
                return (null, "Unable to send this request.");
            var result = new FormData();
            var definitions = JArray.Parse(form.Get<string>("LongxinFields") ?? "[]");
            foreach (var field in definitions)
            {
                var name = (string)field["name"];
                var value = (input.Get<string>(name) ?? string.Empty).Trim();
                if ((bool?)field["required"] == true && value.Length == 0)
                    return (null, "Please complete the required fields.");
                if (value.Length > 4000) return (null, "A field exceeds the maximum length.");
                if ((string)field["type"] == "email" && value.Length > 0 && !MailAddress.TryCreate(value, out _))
                    return (null, "Please enter a valid email address.");
                var options = field["options"] as JArray;
                if (options?.Count > 0 && value.Length > 0 && !options.ToObject<string[]>().Contains(value))
                    return (null, "Please select a valid option.");
                result.Set(name, value);
            }
            foreach (var name in new[] { "SourcePage", "Product" })
            {
                var value = input.Get<string>(name) ?? string.Empty;
                if (value.Length > 1000) return (null, "A field exceeds the maximum length.");
                result.Set(name, value);
            }
            result.Set("RequestId", input.Get<string>("RequestId"));
            return (result, null);
        }
    }
}
