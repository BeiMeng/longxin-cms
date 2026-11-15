using System;
using System.Threading.Tasks;
using System.Threading;
using Microsoft.AspNetCore.Mvc;
using SSCMS.Configuration;
using SSCMS.Core.Utils;
using SSCMS.Models;
using SSCMS.Utils;

namespace SSCMS.Web.Controllers.V1
{
    public partial class FormsController
    {
        private static readonly SemaphoreSlim InquiryLock = new SemaphoreSlim(1, 1);
        [HttpPost, Route(Route)]
        public async Task<ActionResult<FormData>> Submit([FromQuery] SubmitRequest request, [FromBody] FormData formData)
        {
            Form form = null;
            if (request.FormId > 0)
            {
                form = await _formRepository.GetAsync(request.SiteId, request.FormId);
            }
            else if (!string.IsNullOrEmpty(request.FormName))
            {
                form = await _formRepository.GetByTitleAsync(request.SiteId, request.FormName);
            }

            if (form == null) 
            {
                return this.Error(Constants.ErrorNotFound);
            }
            if (form.IsPrivate && (!string.IsNullOrEmpty(form.Get<string>("LongxinFormKey")) ||
                form.Title.StartsWith("Longxin-", StringComparison.Ordinal)))
            {
                if (form.IsClosed || (form.IsTimeout && (form.TimeToStart > DateTime.Now || form.TimeToEnd < DateTime.Now)))
                    return BadRequest(new { message = "This form is currently unavailable." });
                var (data, error) = LongxinInquiryValidator.Validate(form, formData);
                if (error != null) return BadRequest(new { message = error });
                await InquiryLock.WaitAsync();
                try
                {
                    var receiptKey = "Longxin.Receipt." + form.Id + "." + data.Get<string>("RequestId");
                    var receipt = _cacheManager.Get<int>(receiptKey);
                    if (receipt > 0) return new FormData { Id = receipt };
                    var rateKey = "Longxin.Rate." + HttpContext.Connection.RemoteIpAddress;
                    var count = _cacheManager.Get<int>(rateKey);
                    if (count >= 20) return StatusCode(429, new { message = "Too many requests. Please try again later." });
                    _cacheManager.AddOrUpdateAbsolute(rateKey, count + 1, 10);
                    data.SiteId = form.SiteId;
                    data.FormId = form.Id;
                    data.Id = await _formDataRepository.InsertAsync(form, data);
                    _cacheManager.AddOrUpdateAbsolute(receiptKey, data.Id, 10);
                    // 公共提交接口只返回回执，联系方式仅可在后台读取。
                    return new FormData { Id = data.Id };
                }
                finally { InquiryLock.Release(); }
            }
            if (form.IsClosed)
            {
                return this.Error("对不起，表单已被禁用");
            }
            if (form.IsTimeout && (form.TimeToStart > DateTime.Now || form.TimeToEnd < DateTime.Now))
            {
                return this.Error("对不起，表单只允许在规定的时间内提交");
            }

            var isSmsEnabled = await _smsManager.IsSmsEnabledAsync();
            if (isSmsEnabled && form.IsSms)
            {
                var codeKey = GetSmsCodeCacheKey(form.Id, formData.Get<string>("SmsMobile"));
                var (isCodeValid, codeError) = SmsCodeGuard.Verify(_cacheManager, codeKey, formData.Get<string>("SmsCode"), PageUtils.GetIpAddress(Request));
                if (!isCodeValid)
                {
                    return this.Error(codeError);
                }
            }

            var styles = await _formRepository.GetTableStylesAsync(form.Id);

            formData.SiteId = request.SiteId;
            formData.ChannelId = request.ChannelId;
            formData.ContentId = request.ContentId;
            formData.FormId = form.Id;

            formData.Id = await _formDataRepository.InsertAsync(form, formData);
            await _formManager.SendNotifyAsync(form, styles, formData);

            return formData;
        }
    }
}
