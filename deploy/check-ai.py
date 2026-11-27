"""Run privately on the VPS: inspect provider connectivity without printing credentials or response bodies."""
import json
import pathlib
import re
import urllib.error
import urllib.parse
import urllib.request
import sys

config = json.loads(pathlib.Path('/opt/smartrent/secrets/appsettings.Production.json').read_text())['Chatbot']
base = config['BaseUrl'].rstrip('/')
headers = {'Authorization': 'Bearer '+config['ApiKey'], 'Content-Type': 'application/json'}
for endpoint, body in [('models', None), ('chat/completions', {'model':config['Model'], 'messages':[{'role':'user','content':'Hello'}], 'max_tokens':32, 'stream':False})]:
    request=urllib.request.Request(base+'/'+endpoint, headers=headers, data=json.dumps(body).encode() if body else None)
    try:
        with urllib.request.urlopen(request, timeout=25) as response:
            data=json.loads(response.read())
            print(endpoint+': HTTP '+str(response.status))
            if endpoint=='models':
                models=data.get('data',[])
                print('Model count:',len(models),'Configured model listed:',any(m.get('id')==config['Model'] for m in models))
                print('Configured model:',config['Model'])
                print('Available model IDs:',','.join(str(m.get('id','')) for m in models))
            else:
                print('Has choices:',bool(data.get('choices')))
    except urllib.error.HTTPError as error:
        data=error.read()
        print(endpoint+': HTTP '+str(error.code))
        try:
            detail=json.loads(data).get('error',{})
            if isinstance(detail,dict):
                # Only the short error message; explicitly redact any echoed API credential.
                message=str(detail.get('message','')).replace(config['ApiKey'],'[REDACTED]')
                print('Provider message:',message[:300])
        except (ValueError,AttributeError):
            print('Provider returned a non-JSON error page.')
        # Classify a small, fixed allowlist only. Never print provider messages or model/key strings.
        lowered=data.lower()
        for label in (b'invalid_api_key',b'model_not_found',b'insufficient_quota',b'permission_denied',b'unsupported',b'expired',b'no_credentials',b'no available',b'no connected',b'credentials',b'quota',b'upstream',b'capacity',b'provider'):
            if label in lowered: print('Provider classification:',label.decode())
    except Exception as error:
        print(endpoint+': '+type(error).__name__)

if '--probe-fallback' in sys.argv:
    for model in ['cx/gpt-5.6-luna','cx/gpt-6.1-sol']:
        body={'model':model,'messages':[{'role':'user','content':'Hello'}],'max_tokens':32,'stream':False}
        try:
            request=urllib.request.Request(base+'/chat/completions',headers=headers,data=json.dumps(body).encode())
            with urllib.request.urlopen(request,timeout=20) as response:
                result=json.loads(response.read())
                print('Fallback',model,'HTTP',response.status,'has choices:',bool(result.get('choices')))
                break
        except urllib.error.HTTPError as error:
            print('Fallback',model,'HTTP',error.code)
        except Exception as error:
            print('Fallback',model,type(error).__name__)
