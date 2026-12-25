"""仅在无网络、无宿主挂载的临时容器测试入口策略。上游只返回固定状态码。"""
import subprocess


def main():
    script = r"""
set -eu
nginx -v
cat > /tmp/test.conf <<'END'
events {}
http {
  access_log off;
  error_log /dev/stderr crit;
  limit_req_zone $binary_remote_addr zone=sample:1m rate=1r/m;
  server {
    listen 127.0.0.1:18081;
    return 204;
  }
  server {
    listen 127.0.0.1:18080;
    location ~* ^/api/v1/forms/?$ {
      if ($request_method != POST) { return 403; }
      limit_req zone=sample;
      limit_req_status 429;
      proxy_pass http://127.0.0.1:18081;
    }
    location / {
      proxy_pass http://127.0.0.1:18081;
    }
  }
}
END
nginx -c /tmp/test.conf
check() {
  result=$(curl -sS --max-time 3 -o /dev/null -w '%{http_code}' -X "$1" "http://127.0.0.1:18080$2")
  echo "$1 $2 $result"
  test "$result" = "$3"
}
check GET '/api/v1/forms?siteId=1&formId=1' 403
check GET '/api/v1/forms/?siteId=1&formName=sample' 403
check POST /api/v1/forms 204
check POST /api/v1/forms 429
check GET /api/admin/cms/forms/formData 204
check POST /api/stl/actions/dynamic 204
"""
    subprocess.run(['docker', 'run', '--rm', '-i', '--network', 'none', '--pull', 'never',
                    '--entrypoint', 'sh', 'nginx:latest', '-s'],
                   input=script.encode(), check=True, timeout=45)
    print('入口策略样本通过。204 只代表请求到达模拟上游，未连接任何 CMS。')


if __name__ == '__main__':
    main()
