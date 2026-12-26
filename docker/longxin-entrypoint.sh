#!/bin/sh
set -eu
cd /app

if [ "${LONGXIN_AUTO_UPGRADE:-1}" = "1" ]; then
    database=wwwroot/sitefiles/database.sqlite
    template=wwwroot/Template/Content/longxin-detail.html
    if [ -s "$database" ] || [ -f "$template" ]; then
        db_type=$(printf %s "${SSCMS_DATABASE_TYPE:-}" | tr '[:upper:]' '[:lower:]')
        if [ ! -s "$database" ] || [ "$db_type" != "sqlite" ] || [ -z "${SSCMS_SECURITY_KEY:-}" ]; then
            echo "龙鑫升级中止，请检查数据库挂载、SSCMS_DATABASE_TYPE 和 SSCMS_SECURITY_KEY。" >&2
            exit 1
        fi
        dotnet /opt/longxin-migrator/Longxin.Migrator.dll --auto-upgrade
    fi
fi

if [ -s wwwroot/sitefiles/plugins/Longxin.Publishing/Longxin.Publishing.dll ]; then
    set -- "$@" --IsDisablePlugins=false
fi
exec dotnet SSCMS.Web.dll "$@"
