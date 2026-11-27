"""Run on VPS. Use a nonexistent account; never lock or alter a real customer's credentials."""
import json
import urllib.error
import urllib.request

codes=[]
for number in range(22):
    request=urllib.request.Request('https://hhmkk.id.vn/api/v1/auth/login',
        data=json.dumps({'email':'rate-limit-probe@invalid.example.test','password':'NotARealPassword1!'}).encode(),
        headers={'Content-Type':'application/json','X-Forwarded-For':'198.51.100.'+str(number+1)})
    try:
        with urllib.request.urlopen(request,timeout=8) as response: codes.append(response.status)
    except urllib.error.HTTPError as error:
        codes.append(error.code)
assert 429 in codes and all(code in (401,429) for code in codes),codes
print('Login rate limit: PASS; changing a client-supplied forwarding header does not bypass it.')
