export type Me={id:string;alias:string;birth:string;publicAllowed:boolean;csrf:string};
export type Photo={id:string;state:string;reason:string;ai:number|null;rating:number|null;community:number|null;votes:number;preliminary:boolean;published:boolean;created:string;season:string;model_version:string};
let csrf='';
export function setCsrf(value:string){csrf=value}
export class ApiError extends Error {constructor(public status:number,message:string){super(message)}}
export async function api<T>(path:string,method='GET',body?:unknown,key?:string):Promise<T>{
 const headers:Record<string,string>={};
 if(method!=='GET')headers['X-CSRF-Token']=csrf;
 if(key)headers['Idempotency-Key']=key;
 if(body && !(body instanceof FormData))headers['Content-Type']='application/json';
 const perform=()=>fetch('/api/v1'+path,{method,headers,credentials:'same-origin',body:body instanceof FormData?body:body?JSON.stringify(body):undefined});
 let response:Response;
 try { response=await perform() }catch {if(key){try{response=await perform()}catch{throw new ApiError(0,'Не удалось связаться с сервером.')}}else throw new ApiError(0,'Не удалось связаться с сервером.')}
 if(!response.ok){let message='Сервис временно недоступен.';try{message=(await response.json()).message||message}catch{}
 if(response.status===401 && path!=='/me')window.dispatchEvent(new Event('session-expired'));
 throw new ApiError(response.status,message)}
 if(response.status===204)return undefined as T;
 return response.json();
}
