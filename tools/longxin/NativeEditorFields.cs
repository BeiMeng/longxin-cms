using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSCMS.Models;
using SSCMS.Services;

namespace Longxin.Migration
{
    public static class NativeEditorFields
    {
        // 仅覆盖仓储自动补齐的默认样式。显式配置和继承样式均有持久化 ID。
        public static bool ShouldHide(string kind, TableStyle style)
        {
            if (style.Id != 0 || string.IsNullOrEmpty(style.DisplayName)) return false;
            if (kind is not ("product" or "news" or "blog" or "case" or "download")) return false;

            return style.AttributeName switch
            {
                "Author" or "Source" => true,
                "SubTitle" => kind != "product",
                "VideoUrl" or "Body" => kind == "download",
                _ => false
            };
        }

        public static async Task<int> ApplyAsync(IDatabaseManager db, Site site, bool preview = false)
        {
            if (!site.Get<bool>("LongxinManaged") || !site.Get<bool>("LongxinBusinessOnly"))
                return 0;

            var pending = new List<TableStyle>();
            foreach (var channel in await db.ChannelRepository.GetChannelsAsync(site.Id))
            {
                var kind = channel.Get<string>("LongxinBusinessKind");
                if (string.IsNullOrEmpty(kind) || channel.SiteId != site.Id) continue;
                var table = db.ChannelRepository.GetTableName(site, channel);
                var styles = await db.TableStyleRepository.GetContentStylesAsync(site, channel);
                foreach (var style in styles.Where(s => ShouldHide(kind, s)))
                {
                    pending.Add(new TableStyle
                    {
                        RelatedIdentity = channel.Id,
                        TableName = table,
                        AttributeName = style.AttributeName,
                        InputType = style.InputType,
                        DisplayName = string.Empty
                    });
                }
            }

            if (preview) return pending.Count;
            foreach (var style in pending)
            {
                var ids = new List<int> { style.RelatedIdentity };
                if (await db.TableStyleRepository.InsertAsync(ids, style) <= 0)
                    throw new InvalidOperationException($"写入栏目 {style.RelatedIdentity} 字段 {style.AttributeName} 失败");
            }
            return pending.Count;
        }
    }
}
