using System.Threading.Tasks;
using System;
using Newtonsoft.Json.Linq;
using Microsoft.AspNetCore.Mvc;
using Moq;
using SSCMS.Models;
using SSCMS.Repositories;
using SSCMS.Web.Controllers.V1;
using Xunit;

namespace SSCMS.Web.Tests.IntegrationTests
{
    public class LongxinPrivateFormsTests
    {
        [Theory]
        [InlineData("Longxin-3")]
        [InlineData("通用联系咨询")]
        public async Task RenamedFormKeepsRequiredFieldValidation(string title)
        {
            var form = new Form { Id = 2, SiteId = 1, Title = title, IsPrivate = true };
            form.Set("LongxinFormKey", "Longxin-3");
            form.Set("LongxinFields", "[{\"name\":\"email\",\"required\":true,\"type\":\"email\"}]");
            var forms = new Mock<IFormRepository>();
            forms.Setup(x => x.GetByTitleAsync(1, "Longxin-3")).ReturnsAsync(form);
            var data = new Mock<IFormDataRepository>(MockBehavior.Strict);
            var controller = new FormsController(null, null, null, null, null, forms.Object, data.Object);
            var input = new FormData();
            input.Set("RequestId", Guid.NewGuid().ToString());
            var result = await controller.Submit(new FormsController.SubmitRequest {
                SiteId = 1, FormName = "Longxin-3"
            }, input);
            var error = Assert.IsType<BadRequestObjectResult>(result.Result);
            Assert.Equal("Please complete the required fields.", (string)JObject.FromObject(error.Value)["message"]);
            data.VerifyNoOtherCalls();
        }

        [Fact]
        public async Task PrivateFormCannotExposeSubmissionsThroughPublicApi()
        {
            var forms = new Mock<IFormRepository>();
            forms.Setup(x => x.GetAsync(1, 2)).ReturnsAsync(new Form { Id = 2, SiteId = 1, IsPrivate = true });
            var data = new Mock<IFormDataRepository>(MockBehavior.Strict);
            var controller = new FormsController(null, null, null, null, null, forms.Object, data.Object);
            var result = await controller.Get(new FormsController.GetRequest { SiteId = 1, FormId = 2 });
            Assert.Equal(403, Assert.IsType<StatusCodeResult>(result.Result).StatusCode);
            data.VerifyNoOtherCalls();
        }
    }
}
