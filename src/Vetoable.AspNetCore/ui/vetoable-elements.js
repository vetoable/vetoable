var e=globalThis,t=e.ShadowRoot&&(e.ShadyCSS===void 0||e.ShadyCSS.nativeShadow)&&`adoptedStyleSheets`in Document.prototype&&`replace`in CSSStyleSheet.prototype,n=Symbol(),r=/* @__PURE__ */ new WeakMap,i=class{constructor(e,t,r){if(this._$cssResult$=!0,r!==n)throw Error("CSSResult is not constructable. Use `unsafeCSS` or `css` instead.");this.cssText=e,this.t=t}get styleSheet(){let e=this.o,n=this.t;if(t&&e===void 0){let t=n!==void 0&&n.length===1;t&&(e=r.get(n)),e===void 0&&((this.o=e=new CSSStyleSheet).replaceSync(this.cssText),t&&r.set(n,e))}return e}toString(){return this.cssText}},a=e=>new i(typeof e==`string`?e:e+``,void 0,n),o=(e,...t)=>new i(e.length===1?e[0]:t.reduce((t,n,r)=>t+(e=>{if(!0===e._$cssResult$)return e.cssText;if(typeof e==`number`)return e;throw Error(`Value passed to 'css' function must be a 'css' function result: `+e+`. Use 'unsafeCSS' to pass non-literal values, but take care to ensure page security.`)})(n)+e[r+1],e[0]),e,n),s=(n,r)=>{if(t)n.adoptedStyleSheets=r.map(e=>e instanceof CSSStyleSheet?e:e.styleSheet);else for(let t of r){let r=document.createElement(`style`),i=e.litNonce;i!==void 0&&r.setAttribute(`nonce`,i),r.textContent=t.cssText,n.appendChild(r)}},c=t?e=>e:e=>e instanceof CSSStyleSheet?(e=>{let t=``;for(let n of e.cssRules)t+=n.cssText;return a(t)})(e):e,{is:l,defineProperty:u,getOwnPropertyDescriptor:d,getOwnPropertyNames:ee,getOwnPropertySymbols:te,getPrototypeOf:ne}=Object,re=globalThis,ie=re.trustedTypes,ae=ie?ie.emptyScript:``,oe=re.reactiveElementPolyfillSupport,f=(e,t)=>e,se={toAttribute(e,t){switch(t){case Boolean:e=e?ae:null;break;case Object:case Array:e=e==null?e:JSON.stringify(e)}return e},fromAttribute(e,t){let n=e;switch(t){case Boolean:n=e!==null;break;case Number:n=e===null?null:Number(e);break;case Object:case Array:try{n=JSON.parse(e)}catch{n=null}}return n}},ce=(e,t)=>!l(e,t),le={attribute:!0,type:String,converter:se,reflect:!1,useDefault:!1,hasChanged:ce};Symbol.metadata??=Symbol(`metadata`),re.litPropertyMetadata??=/* @__PURE__ */ new WeakMap;var p=class extends HTMLElement{static addInitializer(e){this._$Ei(),(this.l??=[]).push(e)}static get observedAttributes(){return this.finalize(),this._$Eh&&[...this._$Eh.keys()]}static createProperty(e,t=le){if(t.state&&(t.attribute=!1),this._$Ei(),this.prototype.hasOwnProperty(e)&&((t=Object.create(t)).wrapped=!0),this.elementProperties.set(e,t),!t.noAccessor){let n=Symbol(),r=this.getPropertyDescriptor(e,n,t);r!==void 0&&u(this.prototype,e,r)}}static getPropertyDescriptor(e,t,n){let{get:r,set:i}=d(this.prototype,e)??{get(){return this[t]},set(e){this[t]=e}};return{get:r,set(t){let a=r?.call(this);i?.call(this,t),this.requestUpdate(e,a,n)},configurable:!0,enumerable:!0}}static getPropertyOptions(e){return this.elementProperties.get(e)??le}static _$Ei(){if(this.hasOwnProperty(f(`elementProperties`)))return;let e=ne(this);e.finalize(),e.l!==void 0&&(this.l=[...e.l]),this.elementProperties=new Map(e.elementProperties)}static finalize(){if(this.hasOwnProperty(f(`finalized`)))return;if(this.finalized=!0,this._$Ei(),this.hasOwnProperty(f(`properties`))){let e=this.properties,t=[...ee(e),...te(e)];for(let n of t)this.createProperty(n,e[n])}let e=this[Symbol.metadata];if(e!==null){let t=litPropertyMetadata.get(e);if(t!==void 0)for(let[e,n]of t)this.elementProperties.set(e,n)}this._$Eh=/* @__PURE__ */ new Map;for(let[e,t]of this.elementProperties){let n=this._$Eu(e,t);n!==void 0&&this._$Eh.set(n,e)}this.elementStyles=this.finalizeStyles(this.styles)}static finalizeStyles(e){let t=[];if(Array.isArray(e)){let n=new Set(e.flat(1/0).reverse());for(let e of n)t.unshift(c(e))}else e!==void 0&&t.push(c(e));return t}static _$Eu(e,t){let n=t.attribute;return!1===n?void 0:typeof n==`string`?n:typeof e==`string`?e.toLowerCase():void 0}constructor(){super(),this._$Ep=void 0,this.isUpdatePending=!1,this.hasUpdated=!1,this._$Em=null,this._$Ev()}_$Ev(){this._$ES=new Promise(e=>this.enableUpdating=e),this._$AL=/* @__PURE__ */ new Map,this._$E_(),this.requestUpdate(),this.constructor.l?.forEach(e=>e(this))}addController(e){(this._$EO??=/* @__PURE__ */ new Set).add(e),this.renderRoot!==void 0&&this.isConnected&&e.hostConnected?.()}removeController(e){this._$EO?.delete(e)}_$E_(){let e=/* @__PURE__ */ new Map,t=this.constructor.elementProperties;for(let n of t.keys())this.hasOwnProperty(n)&&(e.set(n,this[n]),delete this[n]);e.size>0&&(this._$Ep=e)}createRenderRoot(){let e=this.shadowRoot??this.attachShadow(this.constructor.shadowRootOptions);return s(e,this.constructor.elementStyles),e}connectedCallback(){this.renderRoot??=this.createRenderRoot(),this.enableUpdating(!0),this._$EO?.forEach(e=>e.hostConnected?.())}enableUpdating(e){}disconnectedCallback(){this._$EO?.forEach(e=>e.hostDisconnected?.())}attributeChangedCallback(e,t,n){this._$AK(e,n)}_$ET(e,t){let n=this.constructor.elementProperties.get(e),r=this.constructor._$Eu(e,n);if(r!==void 0&&!0===n.reflect){let i=(n.converter?.toAttribute===void 0?se:n.converter).toAttribute(t,n.type);this._$Em=e,i==null?this.removeAttribute(r):this.setAttribute(r,i),this._$Em=null}}_$AK(e,t){let n=this.constructor,r=n._$Eh.get(e);if(r!==void 0&&this._$Em!==r){let e=n.getPropertyOptions(r),i=typeof e.converter==`function`?{fromAttribute:e.converter}:e.converter?.fromAttribute===void 0?se:e.converter;this._$Em=r;let a=i.fromAttribute(t,e.type);this[r]=a??this._$Ej?.get(r)??a,this._$Em=null}}requestUpdate(e,t,n,r=!1,i){if(e!==void 0){let a=this.constructor;if(!1===r&&(i=this[e]),n??=a.getPropertyOptions(e),!((n.hasChanged??ce)(i,t)||n.useDefault&&n.reflect&&i===this._$Ej?.get(e)&&!this.hasAttribute(a._$Eu(e,n))))return;this.C(e,t,n)}!1===this.isUpdatePending&&(this._$ES=this._$EP())}C(e,t,{useDefault:n,reflect:r,wrapped:i},a){n&&!(this._$Ej??=/* @__PURE__ */ new Map).has(e)&&(this._$Ej.set(e,a??t??this[e]),!0!==i||a!==void 0)||(this._$AL.has(e)||(this.hasUpdated||n||(t=void 0),this._$AL.set(e,t)),!0===r&&this._$Em!==e&&(this._$Eq??=/* @__PURE__ */ new Set).add(e))}async _$EP(){this.isUpdatePending=!0;try{await this._$ES}catch(e){Promise.reject(e)}let e=this.scheduleUpdate();return e!=null&&await e,!this.isUpdatePending}scheduleUpdate(){return this.performUpdate()}performUpdate(){if(!this.isUpdatePending)return;if(!this.hasUpdated){if(this.renderRoot??=this.createRenderRoot(),this._$Ep){for(let[e,t]of this._$Ep)this[e]=t;this._$Ep=void 0}let e=this.constructor.elementProperties;if(e.size>0)for(let[t,n]of e){let{wrapped:e}=n,r=this[t];!0!==e||this._$AL.has(t)||r===void 0||this.C(t,void 0,n,r)}}let e=!1,t=this._$AL;try{e=this.shouldUpdate(t),e?(this.willUpdate(t),this._$EO?.forEach(e=>e.hostUpdate?.()),this.update(t)):this._$EM()}catch(t){throw e=!1,this._$EM(),t}e&&this._$AE(t)}willUpdate(e){}_$AE(e){this._$EO?.forEach(e=>e.hostUpdated?.()),this.hasUpdated||(this.hasUpdated=!0,this.firstUpdated(e)),this.updated(e)}_$EM(){this._$AL=/* @__PURE__ */ new Map,this.isUpdatePending=!1}get updateComplete(){return this.getUpdateComplete()}getUpdateComplete(){return this._$ES}shouldUpdate(e){return!0}update(e){this._$Eq&&=this._$Eq.forEach(e=>this._$ET(e,this[e])),this._$EM()}updated(e){}firstUpdated(e){}};p.elementStyles=[],p.shadowRootOptions={mode:`open`},p[f(`elementProperties`)]=/* @__PURE__ */ new Map,p[f(`finalized`)]=/* @__PURE__ */ new Map,oe?.({ReactiveElement:p}),(re.reactiveElementVersions??=[]).push(`2.1.2`);var ue=globalThis,de=e=>e,fe=ue.trustedTypes,pe=fe?fe.createPolicy(`lit-html`,{createHTML:e=>e}):void 0,me=`$lit$`,m=`lit$${Math.random().toFixed(9).slice(2)}$`,he=`?`+m,ge=`<${he}>`,h=document,g=()=>h.createComment(``),_=e=>e===null||typeof e!=`object`&&typeof e!=`function`,_e=Array.isArray,ve=e=>_e(e)||typeof e?.[Symbol.iterator]==`function`,ye=`[ 	
\f\r]`,v=/<(?:(!--|\/[^a-zA-Z])|(\/?[a-zA-Z][^>\s]*)|(\/?$))/g,be=/-->/g,xe=/>/g,y=RegExp(`>|${ye}(?:([^\\s"'>=/]+)(${ye}*=${ye}*(?:[^ \t\n\f\r"'\`<>=]|("|')|))|$)`,`g`),Se=/'/g,Ce=/"/g,we=/^(?:script|style|textarea|title)$/i,Te=e=>(t,...n)=>({_$litType$:e,strings:t,values:n}),b=Te(1),x=Te(2),S=Symbol.for(`lit-noChange`),C=Symbol.for(`lit-nothing`),Ee=/* @__PURE__ */ new WeakMap,w=h.createTreeWalker(h,129);function De(e,t){if(!_e(e)||!e.hasOwnProperty(`raw`))throw Error(`invalid template strings array`);return pe===void 0?t:pe.createHTML(t)}var Oe=(e,t)=>{let n=e.length-1,r=[],i,a=t===2?`<svg>`:t===3?`<math>`:``,o=v;for(let t=0;t<n;t++){let n=e[t],s,c,l=-1,u=0;for(;u<n.length&&(o.lastIndex=u,c=o.exec(n),c!==null);)u=o.lastIndex,o===v?c[1]===`!--`?o=be:c[1]===void 0?c[2]===void 0?c[3]!==void 0&&(o=y):(we.test(c[2])&&(i=RegExp(`</`+c[2],`g`)),o=y):o=xe:o===y?c[0]===`>`?(o=i??v,l=-1):c[1]===void 0?l=-2:(l=o.lastIndex-c[2].length,s=c[1],o=c[3]===void 0?y:c[3]===`"`?Ce:Se):o===Ce||o===Se?o=y:o===be||o===xe?o=v:(o=y,i=void 0);let d=o===y&&e[t+1].startsWith(`/>`)?` `:``;a+=o===v?n+ge:l>=0?(r.push(s),n.slice(0,l)+me+n.slice(l)+m+d):n+m+(l===-2?t:d)}return[De(e,a+(e[n]||`<?>`)+(t===2?`</svg>`:t===3?`</math>`:``)),r]},ke=class e{constructor({strings:t,_$litType$:n},r){let i;this.parts=[];let a=0,o=0,s=t.length-1,c=this.parts,[l,u]=Oe(t,n);if(this.el=e.createElement(l,r),w.currentNode=this.el.content,n===2||n===3){let e=this.el.content.firstChild;e.replaceWith(...e.childNodes)}for(;(i=w.nextNode())!==null&&c.length<s;){if(i.nodeType===1){if(i.hasAttributes())for(let e of i.getAttributeNames())if(e.endsWith(me)){let t=u[o++],n=i.getAttribute(e).split(m),r=/([.?@])?(.*)/.exec(t);c.push({type:1,index:a,name:r[2],strings:n,ctor:r[1]===`.`?Ne:r[1]===`?`?Pe:r[1]===`@`?Fe:Me}),i.removeAttribute(e)}else e.startsWith(m)&&(c.push({type:6,index:a}),i.removeAttribute(e));if(we.test(i.tagName)){let e=i.textContent.split(m),t=e.length-1;if(t>0){i.textContent=fe?fe.emptyScript:``;for(let n=0;n<t;n++)i.append(e[n],g()),w.nextNode(),c.push({type:2,index:++a});i.append(e[t],g())}}}else if(i.nodeType===8){if(i.data===he)c.push({type:2,index:a});else{let e=-1;for(;(e=i.data.indexOf(m,e+1))!==-1;)c.push({type:7,index:a}),e+=m.length-1}}a++}}static createElement(e,t){let n=h.createElement(`template`);return n.innerHTML=e,n}};function T(e,t,n=e,r){if(t===S)return t;let i=r===void 0?n._$Cl:n._$Co?.[r],a=_(t)?void 0:t._$litDirective$;return i?.constructor!==a&&(i?._$AO?.(!1),a===void 0?i=void 0:(i=new a(e),i._$AT(e,n,r)),r===void 0?n._$Cl=i:(n._$Co??=[])[r]=i),i!==void 0&&(t=T(e,i._$AS(e,t.values),i,r)),t}var Ae=class{constructor(e,t){this._$AV=[],this._$AN=void 0,this._$AD=e,this._$AM=t}get parentNode(){return this._$AM.parentNode}get _$AU(){return this._$AM._$AU}u(e){let{el:{content:t},parts:n}=this._$AD,r=(e?.creationScope??h).importNode(t,!0);w.currentNode=r;let i=w.nextNode(),a=0,o=0,s=n[0];for(;s!==void 0;){if(a===s.index){let t;s.type===2?t=new je(i,i.nextSibling,this,e):s.type===1?t=new s.ctor(i,s.name,s.strings,this,e):s.type===6&&(t=new Ie(i,this,e)),this._$AV.push(t),s=n[++o]}a!==s?.index&&(i=w.nextNode(),a++)}return w.currentNode=h,r}p(e){let t=0;for(let n of this._$AV)n!==void 0&&(n.strings===void 0?n._$AI(e[t]):(n._$AI(e,n,t),t+=n.strings.length-2)),t++}},je=class e{get _$AU(){return this._$AM?._$AU??this._$Cv}constructor(e,t,n,r){this.type=2,this._$AH=C,this._$AN=void 0,this._$AA=e,this._$AB=t,this._$AM=n,this.options=r,this._$Cv=r?.isConnected??!0}get parentNode(){let e=this._$AA.parentNode,t=this._$AM;return t!==void 0&&e?.nodeType===11&&(e=t.parentNode),e}get startNode(){return this._$AA}get endNode(){return this._$AB}_$AI(e,t=this){e=T(this,e,t),_(e)?e===C||e==null||e===``?(this._$AH!==C&&this._$AR(),this._$AH=C):e!==this._$AH&&e!==S&&this._(e):e._$litType$===void 0?e.nodeType===void 0?ve(e)?this.k(e):this._(e):this.T(e):this.$(e)}O(e){return this._$AA.parentNode.insertBefore(e,this._$AB)}T(e){this._$AH!==e&&(this._$AR(),this._$AH=this.O(e))}_(e){this._$AH!==C&&_(this._$AH)?this._$AA.nextSibling.data=e:this.T(h.createTextNode(e)),this._$AH=e}$(e){let{values:t,_$litType$:n}=e,r=typeof n==`number`?this._$AC(e):(n.el===void 0&&(n.el=ke.createElement(De(n.h,n.h[0]),this.options)),n);if(this._$AH?._$AD===r)this._$AH.p(t);else{let e=new Ae(r,this),n=e.u(this.options);e.p(t),this.T(n),this._$AH=e}}_$AC(e){let t=Ee.get(e.strings);return t===void 0&&Ee.set(e.strings,t=new ke(e)),t}k(t){_e(this._$AH)||(this._$AH=[],this._$AR());let n=this._$AH,r,i=0;for(let a of t)i===n.length?n.push(r=new e(this.O(g()),this.O(g()),this,this.options)):r=n[i],r._$AI(a),i++;i<n.length&&(this._$AR(r&&r._$AB.nextSibling,i),n.length=i)}_$AR(e=this._$AA.nextSibling,t){for(this._$AP?.(!1,!0,t);e!==this._$AB;){let t=de(e).nextSibling;de(e).remove(),e=t}}setConnected(e){this._$AM===void 0&&(this._$Cv=e,this._$AP?.(e))}},Me=class{get tagName(){return this.element.tagName}get _$AU(){return this._$AM._$AU}constructor(e,t,n,r,i){this.type=1,this._$AH=C,this._$AN=void 0,this.element=e,this.name=t,this._$AM=r,this.options=i,n.length>2||n[0]!==``||n[1]!==``?(this._$AH=Array(n.length-1).fill(/* @__PURE__ */ new String),this.strings=n):this._$AH=C}_$AI(e,t=this,n,r){let i=this.strings,a=!1;if(i===void 0)e=T(this,e,t,0),a=!_(e)||e!==this._$AH&&e!==S,a&&(this._$AH=e);else{let r=e,o,s;for(e=i[0],o=0;o<i.length-1;o++)s=T(this,r[n+o],t,o),s===S&&(s=this._$AH[o]),a||=!_(s)||s!==this._$AH[o],s===C?e=C:e!==C&&(e+=(s??``)+i[o+1]),this._$AH[o]=s}a&&!r&&this.j(e)}j(e){e===C?this.element.removeAttribute(this.name):this.element.setAttribute(this.name,e??``)}},Ne=class extends Me{constructor(){super(...arguments),this.type=3}j(e){this.element[this.name]=e===C?void 0:e}},Pe=class extends Me{constructor(){super(...arguments),this.type=4}j(e){this.element.toggleAttribute(this.name,!!e&&e!==C)}},Fe=class extends Me{constructor(e,t,n,r,i){super(e,t,n,r,i),this.type=5}_$AI(e,t=this){if((e=T(this,e,t,0)??C)===S)return;let n=this._$AH,r=e===C&&n!==C||e.capture!==n.capture||e.once!==n.once||e.passive!==n.passive,i=e!==C&&(n===C||r);r&&this.element.removeEventListener(this.name,this,n),i&&this.element.addEventListener(this.name,this,e),this._$AH=e}handleEvent(e){typeof this._$AH==`function`?this._$AH.call(this.options?.host??this.element,e):this._$AH.handleEvent(e)}},Ie=class{constructor(e,t,n){this.element=e,this.type=6,this._$AN=void 0,this._$AM=t,this.options=n}get _$AU(){return this._$AM._$AU}_$AI(e){T(this,e)}};(0,ue.litHtmlPolyfillSupport)?.(ke,je),(ue.litHtmlVersions??=[]).push(`3.3.3`);var Le=(e,t,n)=>{let r=n?.renderBefore??t,i=r._$litPart$;if(i===void 0){let e=n?.renderBefore??null;r._$litPart$=i=new je(t.insertBefore(g(),e),e,void 0,n??{})}return i._$AI(e),i},Re=globalThis,E=class extends p{constructor(){super(...arguments),this.renderOptions={host:this},this._$Do=void 0}createRenderRoot(){let e=super.createRenderRoot();return this.renderOptions.renderBefore??=e.firstChild,e}update(e){let t=this.render();this.hasUpdated||(this.renderOptions.isConnected=this.isConnected),super.update(e),this._$Do=Le(t,this.renderRoot,this.renderOptions)}connectedCallback(){super.connectedCallback(),this._$Do?.setConnected(!0)}disconnectedCallback(){super.disconnectedCallback(),this._$Do?.setConnected(!1)}render(){return S}};E._$litElement$=!0,E.finalized=!0,Re.litElementHydrateSupport?.({LitElement:E}),(0,Re.litElementPolyfillSupport)?.({LitElement:E}),(Re.litElementVersions??=[]).push(`4.2.2`);function ze(e,t){return e.can.approve===t.can.approve&&e.can.withdraw===t.can.withdraw&&e.can.apply===t.can.apply&&e.can.revert===t.can.revert}var Be=class{readOnly;constructor(e=!1){this.readOnly=e}byId=/* @__PURE__ */ new Map;listeners=/* @__PURE__ */ new Map;gone=/* @__PURE__ */ new Set;get(e){return this.byId.get(e)}isGone(e){return this.gone.has(e)}put(e){this.readOnly&&(e={...e,can:{approve:!1,withdraw:!1,apply:!1,revert:!1},canTakeBack:!1});let t=this.byId.get(e.id);if(t&&t.version>e.version)return t;if(t&&t.version===e.version&&t.detail===`own`&&e.detail===`list`){if(ze(t,e))return t;e={...t,can:e.can}}this.byId.set(e.id,e),this.gone.delete(e.id);for(let t of[...this.listeners.get(e.id)??[]])t(e);return e}forget(e){this.byId.delete(e),this.gone.add(e);for(let t of[...this.listeners.get(e)??[]])t(null)}subscribe(e,t){let n=this.listeners.get(e);return n||this.listeners.set(e,n=/* @__PURE__ */ new Set),n.add(t),()=>{n.delete(t),n.size===0&&this.listeners.delete(e)}}watched(){return[...this.listeners.keys()]}reader(){return Object.freeze({get:e=>this.get(e),isGone:e=>this.isGone(e)})}},D={listChangeSets:{method:`GET`,path:`/changesets`},proposeChangeSet:{method:`POST`,path:`/changesets`,csrf:!0},getChangeSet:{method:`GET`,path:`/changesets/{id}`},approveChangeSet:{method:`POST`,path:`/changesets/{id}/approve`,csrf:!0,ifMatch:!0},rejectChangeSet:{method:`POST`,path:`/changesets/{id}/reject`,csrf:!0,ifMatch:!0},withdrawChangeSet:{method:`POST`,path:`/changesets/{id}/withdraw`,csrf:!0,ifMatch:!0},applyChangeSet:{method:`POST`,path:`/changesets/{id}/apply`,csrf:!0,ifMatch:!0},revertChangeSet:{method:`POST`,path:`/changesets/{id}/revert`,csrf:!0,ifMatch:!0},listQuestions:{method:`GET`,path:`/changesets/{id}/questions`},askQuestion:{method:`POST`,path:`/changesets/{id}/questions`,csrf:!0},getMeta:{method:`GET`,path:`/meta`},events:{method:`GET`,path:`/events`},getRecordSummary:{method:`GET`,path:`/records/{entity}/summary`},getRecordHistory:{method:`GET`,path:`/records/{entity}/history`},listAudit:{method:`GET`,path:`/audit`},verifyAudit:{method:`GET`,path:`/audit/verify`},exportAudit:{method:`GET`,path:`/audit/export`},listAgentRuns:{method:`GET`,path:`/agents/runs`},getAgentRun:{method:`GET`,path:`/agents/runs/{id}`},getReviewRecord:{method:`GET`,path:`/review-record`},getSettings:{method:`GET`,path:`/settings`},listAgents:{method:`GET`,path:`/agents`},getAgentView:{method:`GET`,path:`/agents/{id}/view`},startConversation:{method:`POST`,path:`/agents/chat/conversations`,csrf:!0},listConversations:{method:`GET`,path:`/agents/chat/conversations`},sendMessage:{method:`POST`,path:`/agents/chat/conversations/{id}/messages`,csrf:!0},listMessages:{method:`GET`,path:`/agents/chat/conversations/{id}/messages`}},Ve=`X-Vetoable-Request`,He=e=>`"v${e}"`;function Ue(e){let t=/^(?:W\/)?"?v(\d+)"?$/.exec((e??``).trim());return t?Number(t[1]):null}function We(e,t={}){return e.replace(/\{(\w+)\}/g,(n,r)=>{let i=t[r];if(i===void 0)throw Error(`Missing path parameter "${r}" for ${e}`);return encodeURIComponent(i)})}function O(e){return typeof e==`object`&&!!e&&!Array.isArray(e)}function k(e,...t){if(O(e))for(let n of t){if(n in e)return e[n];let t=n.charAt(0).toUpperCase()+n.slice(1);if(t in e)return e[t]}}var A=(e,t=``)=>typeof e==`string`?e:typeof e==`number`?String(e):t,j=e=>e==null||e===``?null:A(e),M=(e,t=0)=>typeof e==`number`&&Number.isFinite(e)?e:typeof e==`string`&&e.trim()!==``&&!Number.isNaN(Number(e))?Number(e):t,N=e=>Array.isArray(e)?e:[],P=e=>e===!0||e===`true`,Ge=e=>typeof e==`string`?e:typeof e==`number`||typeof e==`boolean`?String(e):null,Ke={proposed:`proposed`,pending:`waiting`,waiting:`waiting`,approved:`approved`,applied:`applied`,stale:`stale`,rejected:`rejected`,withdrawn:`withdrawn`,reverted:`taken-back`,takenback:`taken-back`,expired:`expired`,failed:`failed`};function qe(e){let t=A(e).trim();return Ke[t.toLowerCase().replace(/[\s_-]/g,``)]??t.toLowerCase()}function Je(e){let t=A(e).trim(),n=/^(.*?)\s+via\s+(?:agent:)?(.+)$/i.exec(t);return n?{raw:t,person:n[1].trim(),via:n[2].trim(),viaId:`agent:${n[2].trim()}`}:{raw:t,person:t,via:null,viaId:null}}function Ye(e){let t=Je(k(e,`author`)),n=A(k(e,`authorName`)).trim(),r=k(e,`authorAgent`),i=k(e,`authorAgentId`),a=typeof r==`string`&&(/^agent:/i.test(r)?r.replace(/^agent:/i,``):r).trim()||null;return{raw:t.raw,person:n||t.person,via:r===void 0?t.via:a,viaId:typeof i==`string`&&i?i:typeof r==`string`&&/^agent:/i.test(r)?r:null}}function F(e){if(typeof e==`string`)return e===``?null:{code:``,text:e};if(!O(e))return null;let t=k(e,`params`);return{code:A(k(e,`code`)),text:A(k(e,`text`)),...O(t)?{params:Object.fromEntries(Object.entries(t).filter(e=>typeof e[1]==`string`||typeof e[1]==`number`))}:{}}}var Xe=[`money`,`number`,`date`,`datetime`,`boolean`,`text`,`masked`];function Ze(e){let t=A(k(e,`type`)).toLowerCase(),n={field:A(k(e,`field`)),before:Ge(k(e,`before`)),after:Ge(k(e,`after`)),ref:j(k(e,`ref`)),label:j(k(e,`label`)),type:Xe.includes(t)?t:null,currency:j(k(e,`currency`)),technical:k(e,`isTechnical`)===!0},r=Ge(k(e,`now`));return r!==null&&(n.now=r),n}var Qe={added:`added`,modified:`modified`,deleted:`deleted`};function $e(e){let t=A(k(e,`kind`),`Modified`).toLowerCase();return{entity:A(k(e,`entity`)),entityLabel:A(k(e,`entityLabel`)).trim()||null,displayName:j(k(e,`displayName`)),key:A(k(e,`key`)),kind:Qe[t]??`modified`,fields:N(k(e,`fields`)).map(Ze),notice:A(k(e,`notice`)).trim()||null,payload:typeof k(e,`payload`)==`string`?k(e,`payload`):null,stampedOnly:k(e,`stampedOnly`)===!0,technical:k(e,`isTechnical`)===!0}}function et(e){let t=A(k(e,`approverId`,`by`));return{by:A(k(e,`approverName`))||t,byId:t,decision:/^reject/i.test(A(k(e,`decision`)))?`reject`:`approve`,at:A(k(e,`atUtc`,`at`)),reason:j(k(e,`reason`)),askedQuestions:M(k(e,`askedQuestions`)),selfApprovalInDevelopment:P(k(e,`selfApprovalInDevelopment`))}}function tt(e){if(!O(e))return null;let t=k(e,`steps`);return{startedBy:A(k(e,`startedBy`),`chat`),startedAt:j(k(e,`startedAtUtc`)),steps:t==null?null:M(t),tools:N(k(e,`tools`)).map(e=>A(e)).filter(Boolean),entitiesRead:N(k(e,`entitiesRead`)).map(e=>A(e)).filter(Boolean),refused:P(k(e,`refused`))}}function I(e,t=`list`){let n=qe(k(e,`status`)),r=N(k(e,`changes`)).map($e),i=r.some(e=>e.fields.some(e=>e.now!==void 0));return{id:A(k(e,`id`)),version:M(k(e,`version`)),detail:t===`own`?`own`:`list`,action:A(k(e,`action`)),actionLabel:j(k(e,`actionLabel`)),title:j(k(e,`title`)),summary:j(k(e,`summary`)),status:n,serverStatus:A(k(e,`status`)),author:Ye(e),initiator:A(k(e,`initiator`),`Human`),requiredApprovals:M(k(e,`requiredApprovals`),1),approvals:M(k(e,`approvals`)),decisions:N(k(e,`decisions`)).map(et),reason:j(k(e,`reason`)),records:r,hasHiddenChanges:P(k(e,`hasChangesYouCannotSee`)),effects:N(k(e,`effects`)).map(e=>({kind:A(k(e,`kind`)),text:A(k(e,`text`))})),revertOf:j(k(e,`revertOf`)),createdAt:A(k(e,`createdAtUtc`)),expiresAt:A(k(e,`expiresAtUtc`)),can:{approve:P(k(e,`canApprove`)),withdraw:P(k(e,`canWithdraw`)),apply:P(k(e,`canApply`)),revert:P(k(e,`canRevert`))},outOfDate:n===`waiting`&&(typeof k(e,`outOfDate`)==`boolean`?k(e,`outOfDate`)===!0:i),deliveryNote:A(k(e,`deliveryNote`)).trim()||null,whyYou:F(k(e,`whyYou`)),canTakeBack:P(k(e,`canTakeBack`)),noTakeBack:F(k(e,`noTakeBack`)),instructions:N(k(e,`instructions`)).filter(O).map(e=>({source:A(k(e,`source`)),id:A(k(e,`id`)),version:typeof k(e,`version`)==`number`?k(e,`version`):0})),isTrial:P(k(e,`isTrial`)),trialNote:F(k(e,`trialNote`)),statusReason:F(k(e,`statusReason`)),runId:j(k(e,`runId`)),agentWork:tt(k(e,`agentWork`)),samePending:N(k(e,`samePending`)).map(e=>({id:A(k(e,`id`)),createdAt:A(k(e,`createdAtUtc`))})).filter(e=>e.id!==``),samePendingText:F(k(e,`samePendingText`)),approverNames:Array.isArray(k(e,`approverNames`))?N(k(e,`approverNames`)).map(e=>A(e)).filter(Boolean):null,appliesOnApprove:k(e,`appliesOnApprove`)===!0,canAsk:P(k(e,`canAsk`)),questionCount:M(k(e,`questionCount`))}}function L(e,t){return{items:N(k(e,`items`)).map(t),next:j(k(e,`next`))}}function nt(e,t){let n={status:e,title:A(k(t,`title`),`HTTP ${e}`),detail:j(k(t,`detail`)),code:j(k(t,`code`)),traceId:j(k(t,`traceId`))},r=k(t,`current`);return r!=null&&(n.current=r),n}function rt(e,t,n){let r=()=>n===``?null:JSON.parse(n);switch(e){case`ready`:return{kind:`ready`,seq:M(t,0)};case`changeset`:{let e=r(),n=A(k(e,`changeSetId`));return n?{kind:`change`,seq:M(t,0),type:A(k(e,`type`)),changeSetId:n,version:M(k(e,`version`))}:null}case`question`:{let e=A(k(r(),`changeSetId`));return e?{kind:`question`,seq:M(t,0),changeSetId:e}:null}case`run`:{let e=A(k(r(),`runId`));return e?{kind:`run`,runId:e}:null}case`resync`:return{kind:`resync`,reason:A(k(r(),`reason`),`too-far-behind`)};case`evicted`:return{kind:`evicted`};default:return null}}var R=class extends Error{problem;constructor(e){super(e.detail??e.title),this.problem=e,this.name=`ApiError`}get status(){return this.problem.status}get code(){if(this.problem.code)return this.problem.code;let e=this.status;return e===0?`network`:e===401?`unauthenticated`:e===403?`forbidden`:e===404?`not-found`:e===409?`conflict`:e===412?`version-mismatch`:e===429?`too-many-requests`:e>=500?`server`:`http-error`}get movedOn(){return this.status===412||this.code===`version-mismatch`}get traceId(){return this.problem.traceId}},it=class{baseUrl;auth;doFetch;extra;constructor(e){this.baseUrl=e.baseUrl.replace(/\/+$/,``),this.auth=e.auth,this.extra=e.headers??{};let t=e.fetch;this.doFetch=t?(...e)=>t(...e):(...e)=>fetch(...e)}url(e,t={}){let n=this.baseUrl+We(e.path,t.params),r=new URLSearchParams;for(let[e,n]of Object.entries(t.query??{}))n!=null&&n!==``&&r.set(e,String(n));let i=r.toString();return i&&(n+=(n.includes(`?`)?`&`:`?`)+i),n}async authorization(){return this.auth===`cookie`?null:`Bearer ${await this.auth.token()}`}async send(e,t={}){let n=await this.once(e,t,`application/json`);return n.retry401?(await this.once(e,t,`application/json`)).answer():n.answer()}async stream(e,t={}){let n=`application/x-ndjson, application/problem+json`,r=await this.fetchOnce(e,t,n);if(r.status===401&&this.auth!==`cookie`&&(r=await this.fetchOnce(e,t,n)),!r.ok||!r.body){let e=await r.text().catch(()=>``),t=null;try{t=e?JSON.parse(e):null}catch{t=null}throw new R(nt(r.ok?0:r.status,t))}return r.body}async once(e,t,n){let r=await this.fetchOnce(e,t,n),i=await r.text(),a=null;if(i)try{a=JSON.parse(i)}catch{a=null}return{retry401:r.status===401&&this.auth!==`cookie`,answer:()=>{if(!r.ok)throw new R(nt(r.status,a));return{status:r.status,body:a,etag:r.headers.get(`ETag`),text:i}}}}async fetchOnce(e,t,n){let r={...this.extra,Accept:n};e.method!==`GET`&&(r[Ve]=`1`),e.ifMatch&&t.version!==void 0&&(r[`If-Match`]=He(t.version)),t.body!==void 0&&(r[`Content-Type`]=`application/json`);let i=await this.authorization();i&&(r.Authorization=i);try{return await this.doFetch(this.url(e,t),{method:e.method,headers:r,credentials:this.auth===`cookie`?`same-origin`:`omit`,body:t.body===void 0?void 0:JSON.stringify(t.body),signal:t.signal})}catch(e){throw t.signal?.aborted?e:new R({status:0,title:`Network error`,detail:null,code:null,traceId:null})}}},at=250,ot=class{opts;transport;cache;listListeners=/* @__PURE__ */ new Set;questionListeners=/* @__PURE__ */ new Set;listTimer=null;constructor(e){this.opts=e,this.transport=new it({baseUrl:e.baseUrl??`/vetoable`,auth:e.auth??`cookie`,fetch:e.fetch}),this.cache=new Be(!!e.readOnly)}onListsChanged(e){return this.listListeners.add(e),()=>this.listListeners.delete(e)}onQuestion(e){return this.questionListeners.add(e),()=>this.questionListeners.delete(e)}questionAsked(e){for(let t of[...this.questionListeners])t(e)}listsMayHaveChanged(){this.listTimer||=setTimeout(()=>{this.listTimer=null;for(let e of[...this.listListeners])e()},at)}stopTimers(){this.listTimer&&clearTimeout(this.listTimer),this.listTimer=null}},st=[`ready`,`changeset`,`question`,`run`,`resync`,`evicted`],ct=`lastEventId`;function lt(e,t){let n=Ue(t);return n!==null&&n>e.version?{...e,version:n}:e}async function ut(e){try{let{body:t}=await e.transport.send(D.getMeta),n=k(t,`features`),r=k(t,`me`),i=k(t,`can`);return{apiVersion:A(k(t,`apiVersion`)),features:O(n)?Object.fromEntries(Object.entries(n).map(([e,t])=>[e,P(t)])):{},me:O(r)?{id:A(k(r,`id`)),name:A(k(r,`name`),A(k(r,`id`))),kind:A(k(r,`kind`),`person`),staff:P(k(r,`staff`))}:null,can:{readAudit:P(k(i,`readAudit`)),viewAgentRuns:P(k(i,`viewAgentRuns`)),administer:P(k(i,`administer`)),viewReviewRecord:P(k(i,`viewReviewRecord`)),viewSettings:P(k(i,`viewSettings`)),rights:O(k(i,`rights`))?Object.fromEntries(Object.entries(k(i,`rights`)).map(([e,t])=>[e,P(t)])):{}},seam:typeof k(t,`seam`)==`number`?k(t,`seam`):0,seamLevel:typeof k(t,`seamLevel`)==`number`?k(t,`seamLevel`):0,packages:N(k(t,`packages`)).filter(O).map(e=>({id:A(k(e,`id`)),name:A(k(e,`name`)),version:A(k(e,`version`)),features:N(k(e,`features`)).map(e=>A(e)),rights:N(k(e,`rights`)).map(e=>A(e))})),extensions:N(k(t,`extensions`)).filter(O).map(e=>({id:A(k(e,`id`)),title:A(k(e,`title`)),group:A(k(e,`group`))===`admin`?`admin`:`main`,script:A(k(e,`script`)),element:A(k(e,`element`)),right:k(e,`right`)==null?null:A(k(e,`right`)),cardSource:k(e,`cardSource`)==null?null:A(k(e,`cardSource`)),cardElement:k(e,`cardElement`)==null?null:A(k(e,`cardElement`))}))}}catch(e){if(e instanceof R&&(e.status===404||e.status===405))return null;throw e}}async function dt(e,t={}){let{body:n}=await e.transport.send(D.listChangeSets,{query:{view:t.view,status:t.status&&t.status.length>0&&t.view!==`waiting-for-me`?t.status.join(`,`):void 0,cursor:t.cursor??void 0,limit:t.limit}}),r=L(n,e=>I(e,`list`));return{items:r.items.map(t=>e.cache.put(t)),next:r.next}}async function ft(e,t){try{let{body:n,etag:r}=await e.transport.send(D.getChangeSet,{params:{id:t}});return e.cache.put(lt(I(n,`own`),r))}catch(n){throw n instanceof R&&n.status===404&&e.cache.forget(t),n}}var pt={approve:D.approveChangeSet,reject:D.rejectChangeSet,withdraw:D.withdrawChangeSet,apply:D.applyChangeSet,revert:D.revertChangeSet};async function z(e,t,n,r,i){try{let{body:a,etag:o}=await e.transport.send(pt[t],{params:{id:n},version:r,body:i}),s=e.cache.put(lt(I(a,`own`),o));return e.listsMayHaveChanged(),t===`revert`&&s.id!==n&&ft(e,n).catch(()=>void 0),s}catch(t){throw t instanceof R&&(t.movedOn&&t.problem.current?e.cache.put(I(t.problem.current)):(t.movedOn||t.status===409||t.status===403||t.status===404||t.status===422)&&await ft(e,n).catch(()=>void 0),e.listsMayHaveChanged()),t}}async function mt(e,t,n){let{body:r}=await e.transport.send(D.proposeChangeSet,{body:{action:t,arguments:n}});return e.cache.put(I(r,`own`))}var ht=2,gt=3e3,_t=[1e3,2e3,4e3,8e3,1e4],vt=3e4,yt=`message`;function bt(e,t){return t>0?`${e}${e.includes(`?`)?`&`:`?`}${ct}=${t}`:e}var xt=class{url;handlers;factory;es=null;lastId;downTimer=null;reopenTimer=null;reportedDown=!1;failures=0;closed=!1;constructor(e,t,n,r=0){this.url=e,this.handlers=t,this.factory=n,this.lastId=r,this.open()}get lastEventId(){return this.lastId}get isClosed(){return this.closed}close(){this.closed=!0,this.clearTimers(),this.es?.close(),this.es=null}reopen(){this.clearTimers(),this.es?.close(),this.closed=!1,this.failures=0,this.reportedDown=!1,this.open()}stop(){this.close(),this.reportedDown=!1,this.handlers.onState(`stopped`)}open(){if(this.closed)return;let e=this.factory(bt(this.url,this.lastId),this.lastId);this.es=e,e.onopen=()=>{this.failures=0,this.markUp()},e.onerror=()=>{if(this.es===e&&(this.markDown(),e.readyState===ht&&!this.closed)){if(e.close(),this.failures>=6){this.stop();return}let t=_t[Math.min(this.failures,_t.length-1)]??1e4;this.failures++,this.reopenTimer=setTimeout(()=>{this.reopenTimer=null,this.open()},t)}};for(let t of[...st,yt])e.addEventListener(t,n=>this.receive(e,t,n))}receive(e,t,n){if(this.closed||this.es!==e)return;if(this.markUp(),t===`evicted`){this.stop();return}let r=Number(n.lastEventId),i=n.lastEventId!==``&&n.lastEventId!=null&&Number.isFinite(r);if((t===`changeset`||t===`question`)&&i&&r<=this.lastId||(i&&r>this.lastId&&(this.lastId=r),t===yt))return;let a;try{a=rt(t,i?String(r):``,typeof n.data==`string`?n.data:``)}catch{return}a&&this.handlers.onEvent(a)}markDown(){this.downTimer||this.reportedDown||(this.downTimer=setTimeout(()=>{this.downTimer=null,this.reportedDown=!0,this.handlers.onState(`reconnecting`)},gt))}markUp(){this.downTimer&&=(clearTimeout(this.downTimer),null),this.reportedDown&&(this.reportedDown=!1,this.handlers.onState(`open`))}clearTimers(){this.downTimer&&clearTimeout(this.downTimer),this.reopenTimer&&clearTimeout(this.reopenTimer),this.downTimer=this.reopenTimer=null}};function St(e,t,n=(...e)=>fetch(...e),r=vt){let i=/* @__PURE__ */ new Map,a=new AbortController,o=null,s={readyState:0,onopen:null,onerror:null,addEventListener(e,t){let n=i.get(e);n||i.set(e,n=/* @__PURE__ */ new Set),n.add(t)},close(){s.readyState=ht,o&&clearTimeout(o),a.abort()}},c=()=>{o&&clearTimeout(o),s.readyState===ht&&a.signal.aborted||(s.readyState=ht,a.abort(),s.onerror?.(new Event(`error`)))},l=()=>{o&&clearTimeout(o),o=setTimeout(c,r)},u=(e,t,n)=>{let r=new MessageEvent(e,{data:t,lastEventId:n});for(let t of[...i.get(e)??[]])t(r)};return(async()=>{try{let r=await n(e,{headers:{Accept:`text/event-stream`,...await t()},signal:a.signal,credentials:`omit`});if(!r.ok||!r.body)return c();s.readyState=1,s.onopen?.(new Event(`open`)),l();let i=r.body.pipeThrough(new TextDecoderStream).getReader(),o=``,d=``;for(;;){let{value:e,done:t}=await i.read();if(t)break;l(),o+=e;let n;for(;(n=o.search(/\r?\n\r?\n/))>=0;){let e=o.slice(0,n);o=o.slice(n).replace(/^\r?\n\r?\n/,``);let t=yt,r=!1,i=[];for(let n of e.split(/\r?\n/)){if(n.startsWith(`:`))continue;let e=n.indexOf(`:`),a=e<0?n:n.slice(0,e),o=e<0?``:n.slice(e+1).replace(/^ /,``);a===`event`?t=o:a===`data`?i.push(o):a===`id`&&(d=o,r=!0)}(i.length>0||t!==yt||r)&&u(t,i.join(`
`),d)}}c()}catch{c()}})(),s}var Ct=[500,1e3,2e3];function wt(e){return e instanceof R?e.status===0||e.status===429||e.status>=500:!0}var Tt=class{core;stream=null;pollTimer=null;users=0;started=!1;lastRefresh=Date.now();stateNow=`connecting`;stateListeners=/* @__PURE__ */ new Set;onOnline=()=>this.cameOnline();onOffline=()=>this.setState(`offline`);onVisible=()=>{document.visibilityState===`visible`&&Date.now()-this.lastRefresh>(this.core.opts.staleAfterMs??6e4)&&this.refreshAll()};constructor(e){this.core=e}get connection(){return this.stateNow}onConnection(e){return this.stateListeners.add(e),()=>this.stateListeners.delete(e)}retain(){this.users++,this.started||this.start();let e=!1;return()=>{e||(e=!0,this.users--,setTimeout(()=>{this.users===0&&this.close()},1e3))}}async refreshAll(){this.lastRefresh=Date.now(),await Promise.all(this.core.cache.watched().map(e=>this.reread(e))),this.core.listsMayHaveChanged()}async reread(e){for(let t=0;;t++){if(!this.started)return;try{await ft(this.core,e);return}catch(e){if(!wt(e)||t>=Ct.length)return;await new Promise(e=>setTimeout(e,Ct[t]))}}}close(){this.stream?.close(),this.stream=null,this.stopPolling(),this.core.stopTimers(),this.started=!1,typeof window<`u`&&(window.removeEventListener(`online`,this.onOnline),window.removeEventListener(`offline`,this.onOffline),document.removeEventListener(`visibilitychange`,this.onVisible))}start(){this.started=!0,typeof window<`u`&&(window.addEventListener(`online`,this.onOnline),window.addEventListener(`offline`,this.onOffline),document.addEventListener(`visibilitychange`,this.onVisible)),this.startPolling(`connecting`),ut(this.core).then(e=>{this.started&&(e?.features.events===!1?this.setState(`polling`):this.openStream())},()=>this.started&&this.openStream())}factory(){let e=this.core.opts;return e.eventSource?e.eventSource:e.auth&&e.auth!==`cookie`?(t,n)=>St(t,async()=>{let e=await this.core.transport.authorization();return{...e?{Authorization:e}:{},...n>0?{"Last-Event-ID":String(n)}:{}}},e.fetch):e=>new EventSource(e,{withCredentials:!0})}openStream(){let e=this.core.transport.url(D.events);this.stream=new xt(e,{onEvent:e=>this.onEvent(e),onState:e=>this.onStreamState(e)},this.factory())}onStreamState(e){e===`reconnecting`?this.setState(`reconnecting`):e===`stopped`&&(this.stream=null,this.startPolling())}onEvent(e){if(e.kind===`ready`)this.stopPolling(),this.setState(`open`),this.refreshAll();else if(e.kind===`change`){let t=this.core.cache.get(e.changeSetId),n=this.core.cache.watched().includes(e.changeSetId);(t&&t.version<e.version||!t&&n)&&this.reread(e.changeSetId),this.core.listsMayHaveChanged()}else e.kind===`question`?(this.core.cache.watched().includes(e.changeSetId)&&this.reread(e.changeSetId),this.core.questionAsked(e.changeSetId)):e.kind===`resync`?this.refreshAll():e.kind===`evicted`&&(this.stream=null,this.startPolling())}startPolling(e=`polling`){this.setState(typeof navigator<`u`&&navigator.onLine===!1?`offline`:e),this.pollTimer||=setInterval(()=>void this.refreshAll(),this.core.opts.pollMs??3e4)}stopPolling(){this.pollTimer&&clearInterval(this.pollTimer),this.pollTimer=null}cameOnline(){this.setState(this.stream?`connecting`:`polling`),this.stream?.reopen(),this.refreshAll()}setState(e){if(e!==this.stateNow){this.stateNow=e;for(let t of[...this.stateListeners])t(e)}}},B=e=>N(e).map(e=>A(e)),Et=e=>Array.isArray(e)?B(e):null,Dt=e=>typeof e==`string`?e:``;function Ot(e){return{id:A(k(e,`id`)),name:A(k(e,`name`))||A(k(e,`id`)).replace(/^agent:/i,``),actions:B(k(e,`actions`)),entities:Et(k(e,`entities`)),source:A(k(e,`source`),`declared`)}}function kt(e){let t=k(e,`ceiling`),n=k(e,`raw`),r=k(n,`describeEntity`);return{agent:A(k(e,`agent`)),agentName:A(k(e,`agentName`))||A(k(e,`agent`)).replace(/^agent:/i,``),profile:A(k(e,`profile`),`declared`),actingFor:A(k(e,`actingFor`)),actingForName:A(k(e,`actingForName`))||A(k(e,`actingFor`)),modelHash:A(k(e,`modelHash`)),ceiling:{actions:B(k(t,`actions`)),entities:Et(k(t,`entities`))},tools:B(k(e,`tools`)),entities:N(k(e,`entities`)).map(e=>({name:A(k(e,`name`)),description:j(k(e,`description`)),readOnly:P(k(e,`readOnly`)),fields:N(k(e,`fields`)).map(e=>({name:A(k(e,`name`)),description:j(k(e,`description`)),sensitive:P(k(e,`sensitive`)),readOnly:P(k(e,`readOnly`))})),links:B(k(e,`links`))})),canPropose:N(k(e,`canPropose`)).map(e=>({action:A(k(e,`action`)),label:A(k(e,`label`),A(k(e,`action`))),approvals:k(e,`approvals`)==null?null:M(k(e,`approvals`))})),notVisible:N(k(e,`notVisible`)).map(e=>({name:A(k(e,`name`)),kind:A(k(e,`kind`),`entity`),reason:F(k(e,`reason`))??{code:``,text:``}})),raw:{describeModel:Dt(k(n,`describeModel`)),describeEntity:O(r)?Object.fromEntries(Object.entries(r).map(([e,t])=>[e,Dt(t)])):{}}}}async function At(e){let{body:t}=await e.transport.send(D.listAgents);return N(k(t,`items`)).map(Ot)}async function jt(e,t,n){let{body:r}=await e.transport.send(D.getAgentView,{params:{id:t},query:{for:n??void 0}});return kt(r)}var Mt=[`answered`,`answering`,`failed`,`interrupted`,`hidden-for-you`],Nt=e=>typeof e==`string`?e:``;function Pt(e){let t=k(e,`value`);return{tool:A(k(e,`tool`)),entity:A(k(e,`entity`)),key:j(k(e,`key`)),field:j(k(e,`field`)),value:typeof t==`string`||typeof t==`number`||typeof t==`boolean`?String(t):null,entityLabel:j(k(e,`entityLabel`)),fieldLabel:j(k(e,`fieldLabel`)),recordName:j(k(e,`recordName`))}}function Ft(e){let t=A(k(e,`answerState`)),n=k(e,`answer`),r=typeof n==`object`&&!!n;return{id:A(k(e,`id`)),seq:Number(k(e,`seq`))||0,askedBy:A(k(e,`askedBy`)),askedByName:A(k(e,`askedByName`))||A(k(e,`askedBy`)),askedAt:A(k(e,`askedAtUtc`)),statusAtAsk:qe(k(e,`statusAtAsk`)),text:Nt(k(e,`text`)),answer:r?{text:Nt(k(n,`text`)),facts:N(k(n,`facts`)).map(Pt)}:null,answerState:Mt.includes(t)?t:`interrupted`}}async function It(e,t,n={}){let{body:r}=await e.transport.send(D.listQuestions,{params:{id:t},query:{cursor:n.cursor??void 0,limit:n.limit}});return L(r,Ft)}async function Lt(e,t,n,r){let{body:i}=await e.transport.send(D.askQuestion,{params:{id:t},body:{id:n,text:r}});return Ft(i)}var Rt=e=>typeof e==`string`?e:null;function zt(e){return{id:A(k(e,`id`)),audience:A(k(e,`audience`),`staff`),agent:A(k(e,`agent`)),createdAt:A(k(e,`createdAtUtc`))}}function Bt(e){return{kind:A(k(e,`kind`),`text`),text:Rt(k(e,`text`)),changeSetId:j(k(e,`changeSetId`)),name:j(k(e,`name`)),summary:Rt(k(e,`summary`)),requestId:j(k(e,`requestId`)),status:j(k(e,`status`))}}function Vt(e){return{id:A(k(e,`id`)),role:A(k(e,`role`))===`me`?`me`:`assistant`,at:j(k(e,`atUtc`)),parts:N(k(e,`parts`)).map(Bt),clientMessageId:j(k(e,`clientMessageId`))}}async function Ht(e,t=20){let{body:n}=await e.transport.send(D.listConversations,{query:{limit:t}});return N(k(n,`items`)).map(e=>({id:A(k(e,`id`)),createdAt:j(k(e,`createdAtUtc`)),updatedAt:j(k(e,`updatedAtUtc`)),title:j(k(e,`title`))})).filter(e=>e.id!==``)}async function Ut(e){let{body:t}=await e.transport.send(D.startConversation);return zt(t)}async function Wt(e,t,n={}){let{body:r}=await e.transport.send(D.listMessages,{params:{id:t},query:{cursor:n.cursor??void 0,limit:n.limit}});return L(r,Vt)}async function Gt(e,t,n,r){let i=t?null:await Ut(e),a=t??i.id,{body:o}=await e.transport.send(D.sendMessage,{params:{id:a},body:{clientMessageId:r,text:n}});return{conversation:i,conversationId:a,messages:N(k(o,`messages`)).map(Vt)}}var Kt=e=>typeof e==`string`?e:null;function qt(e){return{id:A(k(e,`id`)),agent:A(k(e,`agent`)),agentName:A(k(e,`agentName`))||A(k(e,`agent`)).replace(/^agent:/i,``),actingFor:j(k(e,`actingFor`)),actingForName:j(k(e,`actingForName`))??j(k(e,`actingFor`)),kind:A(k(e,`kind`),`chat`),startedAt:A(k(e,`startedAtUtc`)),updatedAt:A(k(e,`updatedAtUtc`)),steps:M(k(e,`steps`)),lastStep:j(k(e,`lastStep`)),proposed:N(k(e,`proposed`)).map(e=>A(e)).filter(Boolean)}}function Jt(e){let t=A(k(e,`role`));return{index:M(k(e,`index`)),kind:A(k(e,`kind`),`notice`),role:t===`user`||t===`assistant`?t:null,text:Kt(k(e,`text`)),name:j(k(e,`name`)),arguments:Kt(k(e,`arguments`)),result:Kt(k(e,`result`)),changeSetId:j(k(e,`changeSetId`)),at:j(k(e,`atUtc`)),fullResultStored:k(e,`fullResultStored`)===!0}}async function Yt(e,t={}){let{body:n}=await e.transport.send(D.listAgentRuns,{query:{mine:t.mine===void 0?void 0:String(t.mine),agent:t.agent,changeSet:t.changeSet,cursor:t.cursor??void 0,limit:t.limit}});return L(n,qt)}async function Xt(e,t,n={}){let{body:r}=await e.transport.send(D.getAgentRun,{params:{id:t},query:{cursor:n.cursor??void 0,limit:n.limit}});return{run:qt(k(r,`run`)),steps:N(k(r,`steps`)).map(Jt),next:j(k(r,`next`))}}function Zt(e){return{changeSetId:A(k(e,`changeSetId`)),at:A(k(e,`atUtc`)),reason:A(k(e,`reason`)),by:A(k(e,`by`)),title:A(k(e,`title`))}}function Qt(e){let t=k(e,`rightFirstTime`);return{agent:A(k(e,`agent`)),agentName:A(k(e,`agentName`))||A(k(e,`agent`)).replace(/^agent:/i,``),action:A(k(e,`action`)),actionLabel:A(k(e,`actionLabel`))||A(k(e,`action`)),suggested:M(k(e,`suggested`)),decided:M(k(e,`decided`)),applied:M(k(e,`applied`)),rejected:M(k(e,`rejected`)),withdrawn:M(k(e,`withdrawn`)),expired:M(k(e,`expired`)),failed:M(k(e,`failed`)),takenBack:M(k(e,`takenBack`)),redone:M(k(e,`redone`)),waiting:M(k(e,`waiting`)),rightFirstTime:typeof t==`number`&&Number.isFinite(t)?t:null,reasons:N(k(e,`reasons`)).map(Zt),moreReasons:k(e,`moreReasons`)===!0}}function $t(e){return{from:A(k(e,`fromUtc`)),to:A(k(e,`toUtc`)),minDecided:M(k(e,`minDecided`),10),items:N(k(e,`items`)).map(Qt)}}async function en(e,t={}){let{body:n}=await e.transport.send(D.getReviewRecord,{query:{agent:t.agent,action:t.action,from:t.from,to:t.to}});return $t(n)}var tn=[`code`,`attribute`,`vetoable.json`,`appsettings`,`policy`,`default`,`fixed`];function nn(e){let t=A(k(e,`source`)),n=k(e,`values`);return{id:A(k(e,`id`)),label:A(k(e,`label`)),value:A(k(e,`value`)),source:(tn.includes(t),t),protects:P(k(e,`protects`)),values:Array.isArray(n)?n.map(e=>A(e)):null,more:Math.max(0,M(k(e,`more`)))}}function rn(e){return{id:A(k(e,`id`)),title:A(k(e,`title`)),items:N(k(e,`items`)).filter(O).map(nn)}}function an(e){return{id:A(k(e,`id`)),title:A(k(e,`title`)),about:A(k(e,`about`)),items:N(k(e,`items`)).filter(O).map(nn),sections:N(k(e,`sections`)).filter(O).map(rn)}}function on(e){let t=A(k(e,`kind`));return{kind:t===`warning`||t===`advice`?t:`note`,text:A(k(e,`text`))}}function sn(e){return{degraded:P(k(e,`degraded`)),attention:N(k(e,`attention`)).filter(O).map(on).filter(e=>e.text!==``),groups:N(k(e,`groups`)).filter(O).map(an)}}async function cn(e){let{body:t}=await e.transport.send(D.getSettings,{});return sn(t)}function ln(e){return{seq:M(k(e,`seq`)),changeSetId:A(k(e,`changeSetId`)),event:A(k(e,`event`)),actor:A(k(e,`actor`)),actorName:A(k(e,`actorName`))||A(k(e,`actor`)),actorAgent:j(k(e,`actorAgent`)),sentence:j(k(e,`sentence`)),package:j(k(e,`package`)),at:A(k(e,`atUtc`,`at`)),payloadJson:A(k(e,`payloadJson`)),prevHash:A(k(e,`prevHash`)),hash:A(k(e,`hash`)),hashVersion:k(e,`hashVersion`)==null?1:M(k(e,`hashVersion`)),masked:P(k(e,`masked`))}}function un(e){return{intact:P(k(e,`intact`)),checked:M(k(e,`checked`)),firstBroken:k(e,`firstBroken`)==null?null:M(k(e,`firstBroken`)),problems:N(k(e,`problems`)).map(e=>({code:A(k(e,`code`)),changeSetId:A(k(e,`changeSetId`)),seq:k(e,`seq`)==null?null:M(k(e,`seq`)),text:A(k(e,`text`)),element:j(k(e,`element`))})),entries:N(k(e,`entries`)).map(e=>{let t=A(k(e,`state`));return{seq:M(k(e,`seq`)),state:t===`broken`||t===`unchecked`?t:`ok`}})}}async function dn(e,t,n){let{body:r}=await e.transport.send(D.getRecordSummary,{params:{entity:t},query:{key:n}});return{entity:A(k(r,`entity`),t),key:A(k(r,`key`),n),waiting:M(k(r,`waiting`)),approved:M(k(r,`approved`)),capped:P(k(r,`capped`)),lastChangeId:j(k(r,`lastChangeId`)),lastChangedAt:j(k(r,`lastChangedAtUtc`))}}async function fn(e,t,n,r={}){let{body:i}=await e.transport.send(D.getRecordHistory,{params:{entity:t},query:{key:n,cursor:r.cursor??void 0,limit:r.limit}});return L(i,t=>({change:e.cache.put(I(k(t,`change`))),audit:N(k(t,`audit`)).map(ln)}))}async function pn(e,t={}){let{body:n}=await e.transport.send(D.listAudit,{query:{changeSet:t.changeSet,record:t.record,actor:t.actor,from:t.from,to:t.to,cursor:t.cursor??void 0,limit:t.limit}});return L(n,ln)}async function mn(e,t){let{body:n}=await e.transport.send(D.verifyAudit,{query:{changeSet:t}});return un(n)}async function hn(e,t,n){let r;try{r=await e.transport.stream(D.exportAudit,{query:{from:t.from,to:t.to}})}catch(e){throw await n.abort?.(e),e}let i={complete:!1,gap:null,entries:0,verify:null,upToSeq:null,bytes:0},a=e=>i.gap??=e,o=-1/0,s=``,c=!1,l=e=>{if(e.trim()===``)return;let t;try{t=JSON.parse(e)}catch{return a(`bad-line`)}if(c)return a(`bad-line`);if(k(t,`verify`)!==void 0){c=!0,i.verify=un(k(t,`verify`)),i.upToSeq=k(t,`upToSeq`)==null?null:M(k(t,`upToSeq`));return}let n=k(t,`seq`);if(typeof n!=`number`)return a(`bad-line`);n<=o&&a(`out-of-order`),o=n,i.entries++};class u extends Error{}let d=async e=>{try{await n.write(e)}catch(e){throw e instanceof gn?e:new u(String(e))}},ee=new TextDecoder,te=r.getReader();try{for(;;){let{value:e,done:t}=await te.read();if(t)break;i.bytes+=e.byteLength,await d(e),s+=ee.decode(e,{stream:!0});let n;for(;(n=s.indexOf(`
`))>=0;)l(s.slice(0,n).replace(/\r$/,``)),s=s.slice(n+1)}s+=ee.decode()}catch(e){return await te.cancel().catch(()=>void 0),await Promise.resolve(n.abort?.(e)).catch(()=>void 0),a(e instanceof gn?`too-large`:e instanceof u?`sink-failed`:`partial-line`),i}if(s.trim()!==``){let e=!1;try{e=k(JSON.parse(s),`verify`)!==void 0}catch{e=!1}e?l(s):a(`partial-line`)}if(c||a(`no-verify-line`),c&&!t.from&&!t.to&&i.verify&&i.verify.checked!==i.entries&&a(`count-mismatch`),i.complete=i.gap===null,i.complete)try{await n.close()}catch(e){await Promise.resolve(n.abort?.(e)).catch(()=>void 0),i.complete=!1,a(`sink-failed`)}else await Promise.resolve(n.abort?.(i.gap)).catch(()=>void 0);return i}var gn=class extends Error{limit;constructor(e){super(`The export is larger than ${e} bytes; choose a shorter range.`),this.limit=e,this.name=`ExportTooLarge`}},_n=67108864;function vn(e=_n){let t=[],n=0,r={aborted:!1,write(r){if(n+=r.byteLength,n>e)throw new gn(e);t.push(r)},close(){},abort(){r.aborted=!0,t=[]},blob:()=>new Blob(t,{type:`application/x-ndjson`})};return r}var yn=class e{#e;#t;#n;#r=null;constructor(e={}){this.#e=new ot(e),this.#t=new Tt(this.#e),this.#n=this.#e.cache.reader()}get baseUrl(){return this.#e.transport.baseUrl}get readOnly(){return!!this.#e.opts.readOnly}#i=null;asViewer(){return this.readOnly?this:this.#i??=new e({...this.#e.opts,readOnly:!0})}get changes(){return this.#n}get connection(){return this.#t.connection}meta(){return this.#r??=ut(this.#e).catch(e=>{throw this.#r=null,e}),this.#r}listChangeSets(e={}){return dt(this.#e,e)}getChangeSet(e){return ft(this.#e,e)}recordSummary(e,t){return dn(this.#e,e,t)}recordHistory(e,t,n={}){return fn(this.#e,e,t,n)}listAgentRuns(e={}){return Yt(this.#e,e)}getAgentRun(e,t={}){return Xt(this.#e,e,t)}getReviewRecord(e={}){return en(this.#e,e)}getSettings(){return cn(this.#e)}listAgents(){return At(this.#e)}getAgentView(e,t){return jt(this.#e,e,t)}listConversations(e=20){return Ht(this.#e,e)}listChatMessages(e,t={}){return Wt(this.#e,e,t)}listQuestions(e,t={}){return It(this.#e,e,t)}listAudit(e={}){return pn(this.#e,e)}verifyAudit(e){return mn(this.#e,e)}exportAudit(e,t){return hn(this.#e,e,t)}approve(e,t,n){return z(this.#e,`approve`,e,t,n===void 0?void 0:{reason:n})}reject(e,t,n){return z(this.#e,`reject`,e,t,{reason:n})}withdraw(e,t){return z(this.#e,`withdraw`,e,t)}apply(e,t){return z(this.#e,`apply`,e,t)}revert(e,t){return z(this.#e,`revert`,e,t)}propose(e,t){return mt(this.#e,e,t)}startConversation(){return Ut(this.#e)}sendChatMessage(e,t,n){return Gt(this.#e,e,t,n)}askQuestion(e,t,n){return Lt(this.#e,e,t,n)}watch(e,t){let n=this.#e.cache.subscribe(e,t),r=this.#t.retain();return()=>{n(),r()}}onListsChanged(e){let t=this.#e.onListsChanged(e),n=this.#t.retain();return()=>{t(),n()}}onQuestion(e){let t=this.#e.onQuestion(e),n=this.#t.retain();return()=>{t(),n()}}onConnection(e){return this.#t.onConnection(e)}refreshAll(){return this.#t.refreshAll()}close(){this.#t.close()}},bn={},xn=/* @__PURE__ */ new Map;function Sn(e){bn={...bn,...e};for(let e of xn.values())e.close();xn.clear()}function Cn(e){let t=(e||bn.baseUrl||`/vetoable`).replace(/\/+$/,``),n=xn.get(t);return n||xn.set(t,n=new yn({...bn,baseUrl:t})),n}function wn(...e){return e.map(e=>e.replace(/\\/g,`\\\\`).replace(/,/g,`\\,`)).join(`,`)}function V(e){let t=[],n=``;for(let r=0;r<e.length;r++){let i=e[r];i===`\\`&&r+1<e.length?n+=e[++r]:i===`,`?(t.push(n),n=``):n+=i}return t.push(n),t}var Tn=/* @__PURE__ */ `changes.baseUrl.readOnly.connection.meta.listChangeSets.getChangeSet.recordSummary.recordHistory.listChatMessages.listConversations.listQuestions.onQuestion.getReviewRecord.getSettings.listAgents.getAgentView.listAgentRuns.getAgentRun.listAudit.verifyAudit.exportAudit.watch.onListsChanged.onConnection.refreshAll.close`.split(`.`),H=class extends Error{action;why;code=`gesture-required`;constructor(e,t){super(`"${e}" needs a person's click on its own button (${t}); a Vetoable window never does it on its own.`),this.action=e,this.why=t,this.name=`NoGestureError`}},En=null,Dn=/* @__PURE__ */ new WeakSet;function On(e,t,n){let r=En,i=e.currentTarget instanceof Element?e.currentTarget:null;En=n?{event:e,element:n,scope:i}:{event:e,element:i};try{return t()}finally{En=r}}function kn(e){let t=e.composedPath()[0];return t instanceof Element?t instanceof HTMLTextAreaElement||t instanceof HTMLSelectElement?!0:t instanceof HTMLInputElement?![`button`,`checkbox`,`radio`,`submit`,`reset`].includes(t.type):t instanceof HTMLElement&&t.isContentEditable:!1}function An(e){let t=En;if(!t)throw new H(e,`no click or key press is being handled`);let n=t.event;if(Dn.has(n))throw new H(e,`that click already did something`);if(!n.isTrusted)throw new H(e,`the event did not come from a person`);let r=typeof KeyboardEvent<`u`&&n instanceof KeyboardEvent?n:null;if(t.scope!==void 0)jn(e,t,r);else{if(n.type!==`click`&&(n.type!==`keydown`||r?.key!==`Enter`&&r?.key!==` `))throw new H(e,`a ${n.type} is not a click`);if(n.type===`keydown`&&t.element?.localName===`button`)throw new H(e,`a key on a button arrives as its click`)}if(!(t.element?.getAttribute(`data-action`)??``).split(/\s+/).includes(e))throw new H(e,`the element clicked is not this action's`);Dn.add(n)}function jn(e,t,n){if(!n||n.type!==`keydown`)throw new H(e,`a shortcut is a key press`);if(n.repeat)throw new H(e,`a key held down repeats`);if(n.ctrlKey||n.altKey||n.metaKey)throw new H(e,`a shortcut has no Ctrl, Alt or Cmd`);if(kn(n))throw new H(e,`a key typed into a field is text`);let r=(t.element?.getAttribute(`data-key`)??``).toLowerCase();if(!r||r!==n.key.toLowerCase())throw new H(e,`that key is not this button's`);if(!t.scope||!t.element||!t.scope.contains(t.element))throw new H(e,`the button is not in the window that has the focus`);if(t.element instanceof HTMLButtonElement&&t.element.disabled)throw new H(e,`the button is disabled`)}function Mn(e){let t=new Set(Tn);return new Proxy(e,{get(e,n){if(typeof n!=`string`)return;let r=Reflect.get(e,n,e);if(t.has(n))return typeof r==`function`?r.bind(e):r;if(typeof r==`function`)return(...t)=>{try{if(e.readOnly)throw new H(n,`this is a read-only view`);An(n)}catch(e){return Promise.reject(e)}return r.apply(e,t)}},set:()=>!1,defineProperty:()=>!1,getPrototypeOf:()=>null})}var Nn={"status.proposed":`Waiting for others`,"status.waiting":`Waiting for others`,"status.approved":`Approved`,"status.applied":`Applied`,"status.stale":`Out of date`,"status.rejected":`Rejected`,"status.withdrawn":`Withdrawn`,"status.taken-back":`Taken back`,"status.expired":`Expired`,"status.failed":`Failed`,"status.out-of-date":`Out of date`,"badge.trial":`Trial`,"instructions.neutral.one":`Made with {n} added instruction ({list}).`,"instructions.neutral.many":`Made with {n} added instructions ({list}).`,"trial.no-apply":`Trial: nothing will be applied.`,"status.waiting.you":`Waiting for you`,"title.fallback":`{action} · {entity} {key}`,"title.fallback.none":`{action}`,"asked.by":`Asked by`,"asked.through":`· via`,"asked.at":`on {when}`,"card.eyebrow.mine":`Waiting for you`,"card.details":`More details`,"line.needed.one":`1 approval needed`,"line.count":`{given} of {required} approvals`,"line.more.one":`1 more approval needed`,"line.more.many":`{n} more approvals needed`,"line.waiting-for":`Waiting for {names}`,"line.or":` or `,"line.applies-now":`Approving applies it now`,"line.policy.money":`it moves money`,"line.policy.declared":`its action asks for it`,"line.policy.decision-about-person":`it decides about a person`,"line.policy.revert":`it takes back what was applied`,"decision.heading":`Decision`,"more.codes":`Effect codes`,"more.log":`Rows it writes to the event log`,"more.run.hide":`Hide the steps`,"sentence.yours":`Waiting for your approval`,"sentence.mine.one":`Waiting for approval — 1 more person needs to approve. You asked for it, so someone else approves.`,"sentence.mine.many":`Waiting for approval — {n} more people need to approve. You asked for it, so someone else approves.`,"sentence.waiting.one":`Waiting for approval — 1 more person needs to approve.`,"sentence.waiting.many":`Waiting for approval — {n} more people need to approve.`,"sentence.approved":`Approved — it is applied next`,"sentence.approved.by":`Approved by {by} — it is applied next`,"sentence.applied":`Approved — applied`,"sentence.applied.by":`Approved by {by} — applied`,"sentence.rejected":`Rejected`,"sentence.rejected.by":`Rejected by {by}`,"sentence.rejected.why":`Rejected by {by}: “{reason}”`,"sentence.out-of-date":`Out of date — ask again`,"sentence.withdrawn":`Withdrawn — nothing was changed`,"sentence.expired":`Expired — nobody decided in time`,"sentence.failed":`Applying it failed — nothing was changed`,"sentence.taken-back":`Applied, then taken back`,"card.no-reason":`No reason given`,"ai.badge":`AI`,"ai.badge.label":`An AI assistant asked for this`,"reason.label":`Reason given:`,"card.run":`How the assistant got here`,"agentWork.chat":`From a chat`,"agentWork.trigger":`Started by the app`,"agentWork.mcp":`From an assistant`,"agentWork.steps.one":`1 step`,"agentWork.steps.many":`{n} steps`,"agentWork.read":`read {list}`,"agentWork.used":`used {list}`,"agentWork.refused":`a rule refused something on the way`,"why.default.one":`Why you: one approval is needed, and yours counts.`,"why.default.many":`Why you: {required} approvals are needed; {given} given so far.`,"why.default.many.none":`Why you: {required} approvals are needed; yours is one of them.`,"diff.will":`What will change (as proposed)`,"diff.did":`What changed`,"diff.would":`What would have changed`,"diff.field":`Field`,"diff.before":`Before`,"diff.after":`After`,"diff.before.sr":`before:`,"diff.after.sr":`after:`,"diff.masked":`Hidden for you`,"dialog.change":`Suggestion`,"dialog.close":`Close`,"diff.now":`now {value}`,"diff.now.masked":`changed since (hidden for you)`,"diff.none":`—`,"diff.record.added":`{entity} (new)`,"diff.record.modified":`{entity} {key}`,"diff.record.deleted":`{entity} {key} (removed)`,"diff.ref":`the new {entity}`,"value.yes":`yes`,"value.no":`no`,"diff.technical.fields.one":`1 technical field`,"diff.technical.fields.many":`{n} technical fields`,"diff.stamped.one":`1 more {entity} record only gets its last-edited time or person updated`,"diff.technical.one":`1 more {entity} record is kept by the system (a counter or marker)`,"diff.technical.many":`{n} more {entity} records are kept by the system (counters or markers)`,"diff.stamped.many":`{n} more {entity} records only get their last-edited time or person updated`,"diff.hidden":`Part of this suggestion touches data you may not see.`,"out-of-date":`This suggestion is out of date. The data changed since it was suggested (shown as “now”), so approving it would apply nothing. Reject it, or the person who asked can withdraw it.`,"effects.will":`After it’s applied`,"effects.did":`Sent after it was applied`,"effects.not":`Planned, not sent: nothing was applied`,"diff.payload":`What it sends`,"approvals.label":`Approvals {given} of {required}`,"approvals.none":`none yet`,"approvals.more":`{n} more needed`,"decision.approve":`{by} approved`,"decision.reject":`{by} rejected`,"decision.self-approval":`self-approval in development`,"nothing-yet":`Nothing has changed yet.`,"explain.approved":`It is applied next.`,"explain.applied":`Changed as approved.`,"explain.stale":`The data changed before it could be applied, so nothing was applied.`,"explain.rejected":`Nothing was changed.`,"explain.withdrawn":`By the person who asked. Nothing was changed.`,"explain.taken-back":`It was applied, then taken back.`,"explain.expired":`Nobody decided in time. Nothing was changed.`,"explain.failed":`Applying it failed. Nothing was changed.`,"action.approve":`Approve`,"action.approve.armed":`Press A again to approve {what}`,"action.approve.busy":`Approving…`,"action.approve.anyway":`Approve anyway`,"action.reject.open":`Reject…`,"action.reject":`Reject`,"action.reject.busy":`Rejecting…`,"action.reject.out-of-date":`Reject: it’s out of date`,"action.reject.out-of-date.reason":`Out of date: the data changed since it was proposed.`,"action.reject.reason":`Why not? (optional)`,"action.cancel":`Cancel`,"action.withdraw":`Withdraw`,"action.withdraw.busy":`Withdrawing…`,"action.withdraw.open":`Withdraw…`,"action.withdraw.confirm":`Withdraw this request?`,"action.withdraw.keep":`Keep it`,"action.apply":`Apply now`,"action.apply.busy":`Applying…`,"action.revert":`Take back`,"action.revert.busy":`Taking back…`,"actions.label":`What you can do`,"announce.status":`Status: {status}.`,loading:`Loading…`,retry:`Try again`,"no-change":`No suggestion to show.`,"error.version-mismatch":`This suggestion moved on while you were looking. Here is how it stands now.`,"error.conflict":`This suggestion was already decided. Here is how it stands now.`,"error.forbidden":`You can no longer do that. Here is how it stands now.`,"error.staff-only":`This is only available to staff.`,"error.refused":`The server refused this: {detail}`,"error.refused.plain":`The server refused this.`,"error.not-found":`This suggestion is no longer available to you.`,"error.unauthenticated":`You are signed out. Sign in again to continue.`,"error.csrf-header-missing":`The request was missing a security header. Reload the page.`,"error.bad-request":`The server could not take this: {detail}`,"error.bad-request.plain":`The server could not take this.`,"error.unavailable":`This is not possible right now. Try again in a moment.`,"error.network":`No connection. Try again when you are back online.`,"error.too-many-requests":`Slow down a little and try again in a few seconds.`,"error.server":`Something went wrong on the server. Try again.`,"error.misconfigured":`Vetoable is not set up correctly on this server. Tell whoever runs it.`,"error.http-error":`Something went wrong. Try again.`,"error.gesture-required":`That needs a click on the button.`,"error.reference":`Reference: {traceId}`,"connection.offline":`You’re offline. Actions come back with the connection.`,"connection.reconnecting":`Reconnecting…`,"list.label":`Suggestions`,"list.title.all":`Suggestions`,"list.title.waiting-for-me":`Suggestions waiting for your decision`,"list.title.mine":`Asked by you`,"list.count.waiting-for-me.one":`1 suggestion waits for you`,"list.count.waiting-for-me.many":`{n} suggestions wait for you`,"list.count.one":`1 suggestion`,"list.count.many":`{n} suggestions`,"list.count.more":`{count}, more below`,"list.empty.waiting-for-me":`No suggestions are waiting for your decision`,"list.empty.waiting-for-me.line":`All caught up.`,"list.via":`· via`,"list.empty.waiting-for-me.asker":`Nothing to decide`,"list.empty.mine-waiting.one":`1 of your suggestions is waiting for someone else.`,"list.empty.mine-waiting.many":`{n} of your suggestions are waiting for someone else.`,"list.to-mine":`See them in Asked by you`,"list.back":`All suggestions`,"list.empty.mine":`You have not made any suggestions.`,"list.empty.mine.filtered":`None of your suggestions are in this list.`,"list.empty.all":`No suggestions to show.`,"list.more":`Show more`,"list.more.busy":`Loading more…`,"list.approvals":`{given} of {required} approvals`,"list.pick":`Choose a suggestion to see it here.`},Pn={"badge.waiting.one":`1 suggestion waits`,"badge.waiting.many":`{n} suggestions wait`,"badge.waiting.capped":`{n}+ suggestions wait`,"badge.approved.one":`1 approved, not applied yet`,"badge.approved.many":`{n} approved, not applied yet`,"badge.approved.capped":`{n}+ approved, not applied yet`,"badge.label":`{text} on {record}`,"history.title":`History of {record}`,"history.empty":`No suggestions for this record yet.`,"history.diff":`What it changes`,"history.journal":`Audit log`,"history.verify":`Check the log`,"history.verify.busy":`Checking…`,"history.open":`Open`,"event.Proposed":`asked for it`,"event.ApprovalAdded":`approved (more approvals needed)`,"event.Approved":`approved`,"event.Rejected":`rejected`,"event.Withdrawn":`withdrew it`,"event.Applied":`applied it`,"event.Expired":`it expired`,"event.Stale":`it went stale: the data had changed`,"event.Failed":`applying failed`,"event.Reverted":`took it back`,"event.RevertProposed":`asked to take it back`,"event.Reinstated":`reinstated it`,"event.ApplyRetryScheduled":`will try applying again`,"event.Asked":`asked a question`,"event.Answered":`got an answer`,"actor.system":`Vetoable`,"actor.via":`{person} through {agent}`,"journal.seq":`entry {seq}`,"journal.seqs":`entries {seqs}`,"journal.questions.one":`1 question asked`,"journal.questions.many":`{n} questions asked`,"journal.hash":`fingerprint {hash}`,"journal.hidden":`Hidden for you`,"journal.state.ok":`intact`,"journal.state.broken":`This entry was changed after it was written`,"journal.state.unchecked":`not checked: an earlier entry was changed`,"verify.intact.one":`The log is intact: 1 entry checked.`,"verify.intact.many":`The log is intact: {n} entries checked.`,"verify.broken":`The log was tampered with: the first changed entry is {seq}.`,"verify.problem.entry-changed":`Entry {seq} was changed after it was written.`,"verify.problem.entries-missing":`Entries of this suggestion are missing.`,"verify.problem.entry-without-change":`Entry {seq} belongs to no suggestion.`,"verify.problem.unknown-version":`Entry {seq} was written by a newer version: this one cannot check it.`,"verify.problem.unknown-event":`Entry {seq} was written by a newer version: this one cannot check it.`,"verify.problem.version-went-back":`Entry {seq} states an older hash version than the entry before it.`,"verify.differs":`The log does not verify: see what differs below.`},Fn={"audit.title":`Audit log`,"audit.search":`Search the log`,"audit.change":`Suggestion`,"audit.change.hint":`The suggestion’s id`,"audit.record":`Record`,"audit.record.hint":`Entity:key, e.g. Order:10249`,"audit.actor":`Person`,"audit.actor.hint":`Their id: what they did, and what an assistant did for them`,"audit.from":`From`,"audit.to":`To (including)`,"audit.find":`Search`,"audit.find.busy":`Searching…`,"audit.clear":`Clear`,"audit.count.one":`1 entry`,"audit.count.many":`{n} entries`,"audit.count.more":`{count}, more below`,"audit.empty":`No entries match.`,"audit.forbidden":`Only auditors can search the whole log. Search by a suggestion’s id to see its entries.`,"audit.open":`Open the suggestion`,"audit.change.short":`suggestion {id}`,"audit.verify":`Check the whole log`,"audit.verify.change":`Check this suggestion’s log`,"audit.verify.busy":`Checking…`,"audit.export":`Export (JSON lines)`,"audit.export.busy":`Exporting… {bytes}`,"audit.export.done":`Exported {n} entries up to entry {seq}. The log checks out.`,"audit.export.broken":`Exported {n} entries up to entry {seq}, but the log does not check out: the first changed entry is {first}.`,"audit.export.incomplete":`Export incomplete: {why} Do not rely on this file; export again.`,"audit.export.gap.no-verify-line":`the answer ended before its final check.`,"audit.export.gap.partial-line":`the connection dropped in the middle of an entry.`,"audit.export.gap.bad-line":`a line is not an entry of the log.`,"audit.export.gap.out-of-order":`the entries are not in order.`,"audit.export.gap.count-mismatch":`the number of entries differs from the number checked.`,"audit.export.gap.too-large":`it is too large to keep in this browser. Choose a shorter range of dates.`,"audit.export.sink-failed":`Couldn’t write the file — check space and permissions, then export again.`,"audit.export.cancelled":`Export cancelled.`},In={"runs.title":`What the assistant did`,"runs.title.mine":`What the assistant did for you`,"runs.count.one":`1 run`,"runs.count.many":`{n} runs`,"runs.count.more":`{count}, more below`,"runs.empty":`The assistant has not done anything here yet.`,"runs.pick":`Choose a run to see its steps.`,"runs.for":`{agent} for {person}`,"runs.alone":`{agent}, on its own`,"runs.kind.chat":`a conversation`,"runs.kind.trigger":`started by the app`,"runs.steps.one":`1 step`,"runs.steps.many":`{n} steps`,"runs.proposed.one":`1 suggestion made`,"runs.proposed.many":`{n} suggestions made`,"run.title":`{who} · {when}`,"run.started":`Started {when}`,"run.gone":`This run is not yours to see, or it is gone.`,"run.more":`Show more steps`,"run.more.busy":`Loading more steps…`,"run.wrote":`{who} wrote`,"run.you":`the person`,"run.called":`Asked {tool}`,"run.sent":`What it sent`,"run.answered":`{tool} answered`,"run.exact":`Exactly what the assistant got back`,"run.fullStored":`Too long, so the assistant got only this part. The full result is stored.`,"raw.exact":`As sent, byte for byte`,"lookup.ok":`answered`,"lookup.no":`refused`,"lookup.rows":`{n} rows`,"lookup.rows.one":`1 row`,"lookup.fields":`{n} fields`,"lookup.fields.one":`1 field`,"run.refused":`Refused: {text}`,"run.proposed":`Made a suggestion`,"run.proposed.hidden":`a suggestion you may not see`,"run.proposed.loading":`a suggestion (loading…)`,"run.empty":`The assistant hasn’t done anything yet`,"run.empty.line":`Its steps appear here as it works.`,"run.lookups":`{n} lookups`,"run.lookups.one":`1 lookup`},Ln={"agents.title":`Assistants`,"agents.profiles":`Profiles: the most each may do`,"agents.default":`an assistant without its own profile`,"agents.default.name":`Any assistant without its own profile`,"agents.declared":`declared`,"agents.default.source":`default`,"agents.may-ask":`May ask for: {list}`,"agents.may-ask.none":`May not ask for anything`,"agents.reads":`Reads: {list}`,"agents.reads.all":`Reads: every entity the person it acts for may read`,"agents.for":`Acting for`,"agents.for.hint":`A person’s id; empty: you`,"agents.for.show":`Show`,"agents.view.title":`What {agent} sees acting for {person}`,"agents.view.fingerprint":`Model fingerprint {hash}`,"agents.can-propose":`It may ask for`,"agents.approvals.one":`needs 1 approval`,"agents.approvals.many":`needs {n} approvals`,"agents.approvals.policy":`approvals decided per suggestion`,"agents.entities":`What it reads`,"agents.entity.read-only":`read only`,"agents.field.sensitive":`it gets ***`,"agents.field.read-only":`read only`,"agents.links":`Linked to {list}`,"agents.not-visible":`What it does not see`,"agents.not-visible.none":`Nothing is hidden from it beyond what you see.`,"agents.kind.entity":`data`,"agents.kind.field":`field`,"agents.kind.action":`action`,"agents.ceiling":`The most it could ever do (its profile)`,"agents.tools":`Its tools`,"agents.raw":`Exactly what its tools answer`,"agents.raw.model":`describe_model`,"agents.raw.entity":`describe_entity {entity}`,"agents.gone":`No such assistant, or it has no profile.`,"agents.forbidden":`Only administrators can see an assistant acting for someone else.`},Rn={"chat.title":`Assistant`,"chat.log":`Conversation with the assistant`,"chat.empty":`Ask the assistant to look something up or to make a suggestion. Every suggestion still needs an approval.`,"chat.you":`You`,"chat.assistant":`Assistant`,"chat.input":`Message to the assistant`,"chat.placeholder":`Ask the assistant…`,"chat.hint":`Enter sends · Shift+Enter starts a new line`,"chat.send":`Send`,"chat.sending":`Sending…`,"chat.thinking":`The assistant is working…`,"chat.not-sent":`Not sent.`,"chat.retry":`Send again`,"chat.new":`New conversation`,"chat.history":`Loading the conversation…`,"chat.error.conflict":`The assistant is still answering the previous message. Try again in a moment.`,"chat.error.rate-limited":`Slow down a little: too many messages in a short time. Try again in a moment.`,"chat.error.unavailable":`The assistant is not available right now. Try again later.`,"chat.error.forbidden":`This chat is for staff.`,"chat.error.not-found":`That conversation is gone; the next message starts a new one.`,"chat.error.too-long":`That message is too long (at most 4000 characters).`,"chat.step":`{summary}`,"chat.working":`Working…`,"chat.working.model":`Working… looking at what’s there`,"chat.working.entity":`Working… checking the {entity}`,"chat.working.reads":`Working… looking things up`,"chat.working.change":`Working… preparing a suggestion`,"chat.work.model":`Looked at what’s there`,"chat.work.entity":`Checked the {entity}`,"chat.work.reads":`Looked things up`,"chat.work.change":`Made a suggestion`,"chat.work.other":`Worked on it`,"chat.work.steps.one":`1 step`,"chat.work.steps.many":`{n} steps`,"chat.notice.change":`Your suggestion “{title}” {what}.`,"chat.notice.what.Pending":`is waiting for approval`,"chat.notice.what.Approved":`was approved`,"chat.notice.what.Applied":`was applied`,"chat.notice.what.Rejected":`was rejected`,"chat.notice.what.Withdrawn":`was withdrawn`,"chat.notice.what.Expired":`expired`,"chat.notice.what.Stale":`is out of date`,"chat.notice.what.Failed":`could not be applied`,"chat.notice.what.Reverted":`was taken back`,"chat.refused":`Refused: {text}`,"chat.change-link":`the suggestion`,"chat.open-in-inbox":`Open in Inbox`,"chat.new.short":`New`,"assistant.title":`Assistant`,"assistant.label":`Assistant`,"assistant.label.new":`Assistant, something new`,"assistant.console":`Open in console`,"assistant.close":`Close`,"chat.request":`Your request {id}: {status}`},zn={"console.title":`Vetoable`,"console.nav":`Sections`,"console.back":`Back to the app`,"console.read-only":`Read-only`,"console.signed-out":`Sign in to use this.`,"console.nothing":`Nothing here is mapped for you yet.`,"console.ext.failed":`This section could not be loaded.`,"console.section.inbox":`Inbox`,"console.section.assistant":`Assistant`,"console.section.history":`History`,"console.admin":`Admin`,"console.signed-in":`Signed in as`,"console.inbox.waiting":`Waiting for you`,"console.inbox.mine":`Asked by you`,"console.inbox.done":`Done`,"console.assistant.earlier":`Your earlier conversations`,"console.assistant.untitled":`A conversation`,"console.section.admin-activity":`Assistant activity`,"console.section.admin-review":`How the assistant is doing`,"console.section.admin-agents":`What the assistant sees`,"console.section.admin-log":`Log integrity & export`,"console.section.admin-settings":`Settings`,"bell.title":`Waiting for your decision`,"bell.none":`Nothing waits for you`,"bell.mine.title":`Your suggestions`,"bell.mine.new.one":`1 new decision on your suggestions`,"bell.mine.new.many":`{n} new decisions on your suggestions`,"bell.mine.rejected":`{by} rejected your {what}`,"bell.mine.rejected.why":`{by} rejected your {what}: “{reason}”`,"bell.mine.approved":`{by} approved your {what}`,"bell.mine.applied":`{by} approved your {what} — applied`,"bell.mine.stale":`Your {what} went out of date`,"bell.mine.expired":`Your {what} expired: nobody decided in time`,"bell.mine.failed":`Your {what} could not be applied`,"bell.all":`All approvals`},Bn={"questions.label":`Questions about this suggestion`,"questions.count":`Questions ({n})`,"questions.ask":`Ask the assistant about this`,"questions.link":`Ask about this`,"questions.loading":`Loading the questions…`,"questions.input":`Question about this suggestion`,"questions.placeholder":`Ask about this suggestion…`,"questions.send":`Send question`,"questions.sending":`Sending…`,"questions.asked":`{who} asked`,"questions.asked-at":`{who} asked · {when}`,"questions.when.now":`just now`,"questions.when.min":`{n} min ago`,"questions.when.hour":`{n} h ago`,"questions.when.day":`{n} d ago`,"questions.at-status":`Asked while {status}`,"questions.answer.label":`Assistant’s explanation`,"questions.answer.basis":`The decision is based on What will change above.`,"questions.fact":`{tool} {what}`,"questions.working":`Working… looking things up`,"questions.facts":`Facts the assistant looked up`,"questions.facts.more":`+{n} more`,"questions.failed":`The assistant could not answer.`,"questions.interrupted":`No answer (interrupted). Ask again.`,"questions.hidden":`{who} asked a question — the answer used data you may not see.`,"questions.closed":`Decided — questions are closed`,"questions.limit-reached":`No more questions can be asked about this suggestion right now.`,"questions.error.decided":`This suggestion was decided in the meantime, so questions are closed. Nothing was sent.`,"questions.error.limit":`That is enough questions for now: the limit was reached. Try again a little later.`,"questions.error.unavailable":`The assistant is not available right now. Nothing was sent; try again later.`,"questions.error.too-long":`That question is too long (at most 1000 characters).`,"questions.error.load":`The questions could not be loaded.`,"decision.asked.one":`asked 1 question`,"decision.asked.many":`asked {n} questions`},Vn={"review.title":`How the assistant is doing`,"review.intro":`What people decided about the assistant’s suggestions, so you can see which ones it gets right.`,"review.window":`Time`,"review.window.7":`Last 7 days`,"review.window.30":`Last 30 days`,"review.window.90":`Last 90 days`,"review.table":`What people decided, by action`,"review.col.action":`Action`,"review.col.decided":`Decided`,"review.col.right":`Right first time`,"review.col.back":`Taken back`,"review.col.redone":`Redone by a person`,"review.waiting":`{n} waiting`,"review.right.pct":`{pct}%`,"review.right.count":`{applied} of {decided}`,"review.right.few":`Fewer than {min} decided: the count only.`,"review.right.none":`Nothing decided yet`,"review.right.bar":`{pct}% right first time`,"review.col.reasons":`Reasons`,"review.reason.blank":`No reason given`,"review.reasons":`Why people said no ({n})`,"review.reasons.none":`No reasons to show`,"review.reasons.list":`Reasons people gave for {action}`,"review.reason.by":`{by} · {when}`,"review.reasons.more":`Showing the 20 newest.`,"review.empty":`The assistant has made no suggestions in this time.`,"review.loading":`Loading…`},Hn={"settings.title":`Settings`,"settings.intro":`Every setting in force, in one place. This page shows them; nothing can be edited here.`,"settings.protects.about":`Settings marked “protects approvals” decide who may approve, apply or see something. They are set in the app’s code or configuration, not on this page.`,"settings.protects":`protects approvals`,"settings.filter":`Find a setting`,"settings.filter.hint":`Type a word, such as “refund” or “policy”`,"settings.filter.count.one":`1 setting matches`,"settings.filter.count.many":`{n} settings match`,"settings.filter.none":`No setting matches “{q}”.`,"settings.attention":`Needs attention`,"settings.attention.none":`Nothing needs attention.`,"settings.attention.warning":`Warning`,"settings.attention.advice":`Advice`,"settings.attention.note":`Note`,"settings.count.one":`1 setting`,"settings.count.many":`{n} settings`,"settings.more":`and {n} more`,"settings.source":`From`,"settings.source.code":`the app’s code`,"settings.source.attribute":`an attribute in the app’s code`,"settings.source.vetoable.json":`vetoable.json`,"settings.source.appsettings":`the app’s configuration`,"settings.source.policy":`the app’s policy`,"settings.source.default":`Vetoable’s default`,"settings.source.fixed":`fixed in this version`,"settings.loading":`Loading…`},Un={...Nn,...Pn,...Fn,...In,...Ln,...Rn,...zn,...Bn,...Vn,...Hn},Wn=/* @__PURE__ */ new Map([[`en`,Un]]);function Gn(e,t){let n=e.toLowerCase();Wn.set(n,{...Wn.get(n)??{},...t})}function Kn(e,t){let n=e.toLowerCase(),r=[n,n.split(`-`)[0],`en`];for(let e of r){let n=Wn.get(e)?.[t];if(n!==void 0)return n}}function qn(e,t){return e.replace(/\{(\w+)\}/g,(e,n)=>n in t?String(t[n]):e)}function Jn(e,t,n={}){return qn(Kn(e,t)??t,n)}function Yn(e,t){let n=t.code?Kn(e,`server.${t.code}`):void 0;return n===void 0?t.text:qn(n,t.params??{})}function Xn(e){return e.parentNode??(e instanceof ShadowRoot?e.host:null)}var Zn=class extends HTMLElement{client=null;resolveClient(){let e=Qn(this),t=this.client??(e&&!this.hasAttribute(`base-url`)?$n(e):Cn(this.getAttribute(`base-url`)));return this.hasAttribute(`read-only`)?t.asViewer():t}connectedCallback(){this.style.display||(this.style.display=`contents`)}};function Qn(e){for(let t=Xn(e);t;t=Xn(t))if(t instanceof Element&&t.localName===`vetoable-root`)return t;return null}function $n(e){return typeof e.resolveClient!=`function`&&customElements.get(`vetoable-root`)&&customElements.upgrade(e),typeof e.resolveClient==`function`?e.resolveClient():Cn(e.getAttribute(`base-url`))}var U=class extends E{static properties={theme:{reflect:!0},headingLevel:{attribute:`heading-level`,type:Number},baseUrl:{attribute:`base-url`},connection:{state:!0}};guarded=null;offConnection=null;constructor(){super(),this.headingLevel=2,this.connection=`connecting`}get api(){if(!this.guarded){let e=Qn(this),t=this.baseUrl?Cn(this.baseUrl):e?$n(e):Cn();this.guarded=Mn(t)}return this.guarded}connectedCallback(){super.connectedCallback(),this.guarded=null,this.connection=this.api.connection,this.offConnection=this.api.onConnection(e=>this.connection=e)}disconnectedCallback(){super.disconnectedCallback(),this.offConnection?.(),this.offConnection=null}get level(){let e=Number(this.headingLevel);return Number.isInteger(e)&&e>=1&&e<=6?e:2}get subLevel(){return Math.min(6,this.level+1)}get locale(){for(let e=this;e;e=Xn(e))if(e instanceof Element&&e.getAttribute(`lang`))return e.getAttribute(`lang`);return`en`}get currency(){for(let e=this;e;e=Xn(e))if(e instanceof Element&&e.getAttribute(`currency`))return e.getAttribute(`currency`).toUpperCase();return null}get words(){return{t:(e,t)=>this.t(e,t),locale:this.locale,currency:this.currency}}t(e,t){return Jn(this.locale,e,t)}server(e){return Yn(this.locale,e)}emit(e,t,n=!1){return this.dispatchEvent(new CustomEvent(e,{detail:t,bubbles:!0,composed:!0,cancelable:n}))}openChange(e){if(!this.emit(`vetoable-open`,e,!0)||!e.changeId&&!(e.entity&&e.key))return;let t=document.createElement(`vetoable-change-dialog`);t.changeId=e.changeId,t.entity=e.entity??null,t.recordKey=e.key??null,this.theme&&t.setAttribute(`theme`,this.theme),this.baseUrl&&t.setAttribute(`base-url`,this.baseUrl),this.after(t)}readErrorText(e){return e instanceof R&&e.status===403?(this.emit(`vetoable-error`,{code:e.code,status:e.status,traceId:e.traceId}),this.t(`error.staff-only`)):this.errorText(e).text}async notStaff(){try{let e=await this.api.meta();return!!e?.me&&!e.me.staff}catch{return!1}}errorText(e){if(e instanceof H)return console.warn(`[vetoable]`,e.message),{code:e.code,text:this.t(`error.gesture-required`)};if(e instanceof R){let t=e.code,n=`error.${t}`,r=n in er,i=e.problem.detail??(/^HTTP \d{3}$/.test(e.problem.title)?null:e.problem.title),a=n===`error.refused`||n===`error.bad-request`,o=this.t(r?a&&!i?`${n}.plain`:n:`error.http-error`,{detail:i??``});return(e.status>=500||!r)&&e.traceId&&(o+=` ${this.t(`error.reference`,{traceId:e.traceId})}`),this.emit(`vetoable-error`,{code:t,status:e.status,traceId:e.traceId}),{code:t,text:o}}return console.error(`[vetoable]`,e),{code:`http-error`,text:this.t(`error.http-error`)}}},er={"error.version-mismatch":!0,"error.conflict":!0,"error.forbidden":!0,"error.refused":!0,"error.not-found":!0,"error.unauthenticated":!0,"error.csrf-header-missing":!0,"error.bad-request":!0,"error.unavailable":!0,"error.network":!0,"error.too-many-requests":!0,"error.server":!0,"error.http-error":!0};function W(e,t){customElements.get(e)||customElements.define(e,t)}W(`vetoable-root`,Zn);try{CSS.registerProperty({name:`--_vt-base`,syntax:`<length>`,inherits:!0,initialValue:`15px`})}catch{}var G=o`
  :host {
    /* type: the host's own font and size unless it sets the tokens (the windows blend into the page they are in) */
    --_voice: var(--vt-font-voice, inherit);
    --_mono: var(--vt-mono, ui-monospace, 'SF Mono', SFMono-Regular, Menlo, monospace);
    --_vt-base: var(--vt-text-md, 1em);
    --_xs: var(--vt-text-xs, calc(var(--_vt-base) * 0.8));
    --_sm: var(--vt-text-sm, calc(var(--_vt-base) * 0.9));
    --_md: var(--_vt-base);
    --_voice-size: var(--vt-text-voice, calc(var(--_vt-base) * 1.1667));
    --_lg: var(--vt-text-lg, calc(var(--_vt-base) * 1.4667));
    --_row: var(--vt-text-row, calc(var(--_vt-base) * 1.1333));
    --_title-compact: calc(var(--_vt-base) * 1.2);
    --_empty: var(--vt-text-empty, calc(var(--_vt-base) * 1.3333));
    --_lg-phone: calc(var(--_vt-base) * 1.3333);
    --_voice-phone: calc(var(--_vt-base) * 1.1);
    /* rhythm and shape */
    --_u: var(--vt-space, 4px);
    --_space: calc(var(--_u) * 4);
    --_radius-card: var(--vt-radius-card, 18px);
    --_radius: var(--vt-radius-block, 12px);
    --_radius-chip: var(--vt-radius-chip, 999px);
    --_radius-code: var(--vt-radius-code, 6px);
    --_shadow: var(--vt-shadow, 0 1px 2px light-dark(rgb(21 23 26 / 0.05), rgb(0 0 0 / 0.5)), 0 8px 24px light-dark(rgb(21 23 26 / 0.06), transparent));
    /* surfaces: graphite */
    --_page: var(--vt-bg, light-dark(#ffffff, #111214));
    --_bg: var(--vt-surface, light-dark(#ffffff, #191b1e));
    --_soft: var(--vt-soft, light-dark(#f4f5f7, #212428));
    --_line: var(--vt-line, light-dark(#e2e5e9, #30343a));
    --_ink: var(--vt-ink, light-dark(#15171a, #eceef1));
    --_muted: var(--vt-muted, light-dark(#5d6470, #a3a9b1));
    /* meaning: one job per colour; accents only on small marks, never large neighbouring fills */
    /* the accent is the host's (--vt-accent); without one, its ink: Approve, links, focus and the chosen row are neutral.
       Magenta stays only on the small AI mark (✦), unless the host's accent takes it too. */
    --_accent: var(--vt-accent, var(--_ink));
    --_on-accent: var(--vt-on-accent, var(--_bg));
    --_ai: var(--vt-accent, light-dark(#b0106a, #ff6bbd));
    --_voice-bg: var(--vt-voice-bg, color-mix(in srgb, var(--_accent) 8%, var(--_bg)));
    --_emerald: var(--vt-emerald, var(--vt-add, light-dark(#0b7a50, #3fd99a)));
    --_emerald-soft: var(--vt-emerald-soft, light-dark(#e2f4eb, #143326));
    --_danger: var(--vt-danger, light-dark(#b42329, #ff7d7d));
    --_warn: var(--vt-warn, light-dark(#875800, #f0c46a));
    --_warn-soft: var(--vt-warn-soft, light-dark(#fbf0d9, #33291a));
    /* old names, kept: the new value is emerald */
    --_add: var(--_emerald);
    --_add-ink: var(--_emerald);
    --_add-bg: var(--_emerald-soft);
    --_del-ink: var(--_danger);
    --_del-bg: color-mix(in srgb, var(--_danger) 10%, var(--_bg));
    --_warn-ink: var(--_warn);
    --_warn-bg: var(--_warn-soft);
    --_tap: 44px;
    display: block;
    font-family: var(--vt-font, inherit);
    font-size: var(--vt-text-md, inherit);
    color: var(--_ink);
    line-height: 1.55;
    container-type: inline-size;
  }
  :host([theme='light']) {
    color-scheme: light;
  }
  :host([theme='dark']) {
    color-scheme: dark;
  }
  :host([hidden]) {
    display: none;
  }
  * {
    box-sizing: border-box;
  }
  .vh {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
    white-space: nowrap;
  }
  .muted {
    color: var(--_muted);
  }
  button,
  input,
  textarea,
  select {
    font: inherit;
  }
  /* A section's label: xs, upper case, muted. */
  .eyebrow {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
  }
  .btn {
    display: inline-flex;
    align-items: center;
    justify-content: center;
    gap: calc(var(--_u) * 2);
    min-height: var(--_tap);
    padding: 0 18px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    background: var(--_bg);
    color: var(--_ink);
    font-weight: 600;
    font-size: var(--_md);
    line-height: 1;
    cursor: pointer;
  }
  .btn.primary {
    background: var(--_accent);
    border-color: var(--_accent);
    color: var(--_on-accent);
  }
  /* Reject: danger text on the surface, never a red block. */
  .btn.danger {
    color: var(--_danger);
  }
  /* Reject leading (out of date): still red words on the surface, with a red edge. */
  .btn.danger.lead {
    border-color: var(--_danger);
  }
  .btn:disabled {
    opacity: 0.6;
    cursor: progress;
  }
  /* A shortcut, shown in its button only where there is a keyboard. */
  kbd {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    font-family: var(--_mono);
    border: 1px solid color-mix(in srgb, currentColor 35%, transparent);
    border-bottom-width: 2px;
    border-radius: 5px;
    padding: 2px 5px;
    color: inherit;
  }
  @media not ((hover: hover) and (pointer: fine)) {
    kbd {
      display: none;
    }
  }
  @container (max-width: 520px) {
    kbd {
      display: none;
    }
  }
  :focus-visible,
  .btn:focus-visible,
  .linkish:focus-visible,
  [tabindex]:focus-visible,
  input:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .linkish {
    padding: 0;
    border: 0;
    background: none;
    color: var(--_accent);
    font: inherit;
    font-weight: 600;
    text-align: left;
    cursor: pointer;
    text-decoration: underline;
    text-decoration-thickness: 1px;
    text-underline-offset: 3px;
    overflow-wrap: anywhere;
    min-height: 32px;
  }
  /* A status pill: xs 600, radius 6, a stage icon before the words (icons.ts). */
  .pill {
    display: inline-flex;
    align-items: center;
    gap: 6px;
    padding: 4px 7px;
    border-radius: var(--_radius-code);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    background: var(--_soft);
    border: 1px solid var(--_line);
    color: var(--_ink);
    white-space: nowrap;
  }
  .pill svg {
    width: 16px;
    height: 11px;
    flex: none;
  }
  .pill[data-status='waiting'],
  .pill[data-status='proposed'] {
    color: var(--_accent);
    border-color: color-mix(in srgb, var(--_accent) 30%, transparent);
    background: var(--_voice-bg);
  }
  .pill[data-status='approved'],
  .pill[data-status='applied'] {
    color: var(--_emerald);
    border-color: color-mix(in srgb, var(--_emerald) 30%, transparent);
    background: var(--_emerald-soft);
  }
  .pill[data-status='rejected'],
  .pill[data-status='failed'] {
    color: var(--_danger);
  }
  .pill[data-status='stale'],
  .pill[data-status='out-of-date'],
  .pill[data-status='hidden'] {
    color: var(--_warn);
    border-color: color-mix(in srgb, var(--_warn) 30%, transparent);
    background: var(--_warn-soft);
  }
  /* Time: mono xs muted, at the end of a row. */
  .time {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
    white-space: nowrap;
  }
  /* The AI's mark: a small accent sparkle on its wash. */
  .ai {
    display: inline-grid;
    place-items: center;
    padding: 0 6px;
    border-radius: var(--_radius-code);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.04em;
    background: var(--_voice-bg);
    color: var(--_ai);
    vertical-align: 0.1em;
  }
  .banner {
    margin: 0;
    padding: 8px var(--_space);
    font-size: var(--_sm);
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
`,tr=e=>e.trim()!==``&&!Number.isNaN(Number(e));function K(e,t,n){if(n===null)return e.t(`diff.none`);try{switch(t.type){case`money`:{if(!tr(n))return n;let r=t.currency??e.currency;return r?new Intl.NumberFormat(e.locale,{style:`currency`,currency:r}).format(Number(n)):new Intl.NumberFormat(e.locale,{minimumFractionDigits:2,maximumFractionDigits:2}).format(Number(n))}case`number`:return tr(n)?new Intl.NumberFormat(e.locale).format(Number(n)):n;case`date`:if(/^\d{4}-\d{2}-\d{2}$/.test(n)){let t=/* @__PURE__ */ new Date(`${n}T00:00:00`);return Number.isNaN(t.getTime())?n:new Intl.DateTimeFormat(e.locale,{dateStyle:`medium`}).format(t)}return ir(n)??n;case`datetime`:return ir(n)??n;case`boolean`:return/^(true|1|yes)$/i.test(n)?e.t(`value.yes`):/^(false|0|no)$/i.test(n)?e.t(`value.no`):n;default:return nr.test(n)?ir(n)??n:n}}catch{return n}}var nr=/^\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:?\d{2})$/i,rr=/* @__PURE__ */ new Map;function ir(e,t){let n=new Date(e.replace(/(\.\d{3})\d+/,`$1`).replace(` `,`T`));if(Number.isNaN(n.getTime()))return null;let r=t??``,i=rr.get(r);return i||rr.set(r,i=new Intl.DateTimeFormat(t,{dateStyle:`medium`,timeStyle:`short`})),i.format(n)}function ar(e){return e.label??e.field}function q(e,t){return t||e.replace(/([a-z0-9])([A-Z])/g,`$1 $2`).replace(/^./,e=>e.toUpperCase())}function or(e,t,n){let r=q(t.entity,t.entityLabel);if(t.kind===`added`)return e.t(`diff.record.added`,{entity:r});let i=n(t.key).join(` · `);return e.t(t.kind===`deleted`?`diff.record.deleted`:`diff.record.modified`,{entity:r,key:i})}function sr(e,t){let n=e=>e.flatMap(e=>e.fields).find(e=>e.type===`money`&&e.after!==null),r=n(t.records.filter(e=>e.kind===`added`))??n(t.records);return r?K(e,r,r.after):null}function cr(e,t,n){let r=t.records.find(e=>e.kind!==`added`)??t.records[0];return r?or(e,r,n):null}function lr(e){return e.actionLabel??e.action}function J(e,t,n){if(t.title)return t.title;let r=sr(e,t),i=r?`${lr(t)} ${r}`:lr(t),a=cr(e,t,n);return a?`${i} · ${a}`:i}function ur(e,t){return t.summary??null}function dr(e,t=120){let n=e.trim();if(n.length<=t)return n;let r=n.slice(0,t),i=-1;for(let e of r.matchAll(/[.!?](?=\s)/g))i=e.index+1;if(i>=Math.floor(t/3))return`${r.slice(0,i)} …`;let a=r.search(/\s\S*$/);return`${(a>0?r.slice(0,a):r).replace(/[\s,;:–—-]+$/,``)}…`}function fr(e,t,n){let r=dr(e);return r===e.trim()?b`<span class=${t} part=${n??C}>${e}</span>`:b`<span class=${t} part=${n??C} title=${e}><span aria-hidden="true">${r}</span><span class="vh">${e}</span></span>`}function pr(e,t){let n=J(e,t,V),r=/^(.*?\S)\s*·?\s*(#[^\s·]+)$/.exec(n);if(!r)return b`${n}`;let i=r[1].lastIndexOf(` `);return b`${i<0?``:r[1].slice(0,i+1)}<span class="glue">${i<0?r[1]:r[1].slice(i+1)}&nbsp;<span class="key" part="key">${r[2]}</span></span>`}function mr(e){if(e===null)return``;try{JSON.parse(e)}catch{return e}let t=hr(e);return t.kind===`string`?t.text:gr(t,``)}function hr(e){let t=0,n=()=>{for(;/\s/.test(e[t]??``);)t++},r=()=>{n();let i=e[t];if(i===`"`){let n=t+1;for(;e[n]!==`"`;)n+=e[n]===`\\`?2:1;let r=JSON.parse(e.slice(t,n+1));return t=n+1,{kind:`string`,text:r}}if(i===`[`){t++;let i=[];if(n(),e[t]===`]`)return t++,{kind:`array`,items:i};for(;;)if(i.push(r()),n(),e[t++]===`]`)return{kind:`array`,items:i}}if(i===`{`){t++;let i=[];if(n(),e[t]===`}`)return t++,{kind:`object`,members:i};for(;;){let a=r();if(n(),t++,i.push([a.text,r()]),n(),e[t++]===`}`)return{kind:`object`,members:i}}}let a=t;for(;t<e.length&&!/[\s,\]}]/.test(e[t]);)t++;return{kind:`literal`,text:e.slice(a,t)}};return r()}function gr(e,t){if(e.kind===`string`)return`"${e.text}"`;if(e.kind===`literal`)return e.text;let n=`${t}  `;if(e.kind===`array`)return e.items.length===0?`[]`:`[\n${e.items.map(e=>n+gr(e,n)).join(`,
`)}\n${t}]`;let r=e.members.filter(([,e])=>e.kind!==`literal`||e.text!==`null`);return r.length===0?`{}`:`{\n${r.map(([e,t])=>`${n}"${e}": ${gr(t,n)}`).join(`,
`)}\n${t}}`}function _r(e,t){let n=t??``,r=mr(t);return b`<pre class="code" part="raw">${r}</pre>
    ${r===n?C:b`<details class="exact">
          <summary>${e.t(`raw.exact`)}</summary>
          <pre class="code raw" part="raw-exact">${n}</pre>
        </details>`}`}var vr={line:[30,20,2],head:[22,15,2.6],pill:[16,11,2.6]},yr={propose:x`<path class="i-m" d="M6 58H102"/><circle class="i-ink" cx="22" cy="58" r="3.5"/><path class="i-dash" d="M22 58c16 0 14-32 34-32h14"/><circle class="i-bg" cx="78" cy="26" r="6"/>`,review:x`<path class="i-m" d="M6 58H102"/><path d="M14 58c14 0 12-32 30-32h4"/><circle class="i-bg" cx="54" cy="26" r="6"/><path d="M68 12v30M84 12v30M68 16h16"/><path class="i-m i-dash" d="M90 26h10"/>`,apply:x`<path d="M6 58H102"/><path class="i-m" d="M30 10v26M46 10v26"/><path d="M12 22h46c14 0 14 36 30 36"/><circle class="i-acc" cx="88" cy="58" r="6"/>`,undo:x`<path d="M6 58H102"/><circle class="i-bg" cx="82" cy="58" r="5"/><path class="i-dash" d="M77 54c-6-26-40-26-44 0"/><path d="M27 48l6 7 6-7"/>`};function br(e,t){let[n,r,i]=vr[t];return b`<svg class="stage" data-stage=${e} width=${n} height=${r} viewBox="0 0 108 72" aria-hidden="true" focusable="false"
    fill="none" stroke="currentColor" stroke-width=${i} stroke-linecap="round" stroke-linejoin="round"
  >${yr[e]}</svg>`}function xr(e){return e===`waiting`||e===`proposed`||e===`approved`||e===`out-of-date`?`review`:e===`applied`?`apply`:e===`taken-back`?`undo`:null}var Sr={inbox:x`<circle class="i-wash" cx="150" cy="92" r="78"/><path d="M20 140H260" stroke-width="3"/><path d="M150 52v60M182 52v60M150 60h32"/><circle class="i-bg" cx="110" cy="140" r="7"/><path class="i-m i-dash" d="M40 140h60"/><circle class="i-acc" cx="230" cy="140" r="8"/>`,run:x`<circle class="i-wash" cx="140" cy="90" r="78"/><path d="M20 140H260" stroke-width="3"/><circle class="i-ink" cx="60" cy="140" r="6"/><path class="i-m i-dash" d="M60 140c40 0 36-70 80-70h20"/><rect class="i-bg" x="160" y="48" width="58" height="46" rx="10"/><path class="i-m" d="M172 64h26M172 78h34"/>`};function Cr(e,t,n,r=!1){let[i,a]=r?[150,100]:[216,144];return b`<div class="empty-state" part="empty" data-kind=${e}>
    <svg width=${i} height=${a} viewBox="0 0 280 180" aria-hidden="true" focusable="false"
      fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round">${Sr[e]}</svg>
    <p class="empty-h">${t}</p>
    ${n?b`<p class="empty-l">${n}</p>`:C}
  </div>`}var wr=new Intl.DateTimeFormat(void 0,{dateStyle:`medium`,timeStyle:`short`}),Tr=new Intl.DateTimeFormat(void 0,{timeStyle:`short`});function Y(e,t=!1,n=Date.now()){if(!e)return C;let r=new Date(e);if(Number.isNaN(r.getTime()))return C;let i=t===`clock`?Tr.format(r):t?Er(r.getTime(),n):wr.format(r);return b`<time class="time" datetime=${e} title=${wr.format(r)}>${i}</time>`}function Er(e,t){let n=Math.max(0,Math.round((t-e)/1e3));return n<60?`now`:n<3600?`${Math.floor(n/60)}m`:n<86400?`${Math.floor(n/3600)}h`:`${Math.floor(n/86400)}d`}function Dr(e,t){return b`<code class="call" part="call"><span class="fn">${e}</span>${t?b` <span class="arg">${t}</span>`:C}</code>`}function Or(e){if(!e)return null;try{let t=JSON.parse(e);if(t&&typeof t==`object`&&!Array.isArray(t)){let e=Object.values(t).filter(e=>typeof e==`string`||typeof e==`number`);return e.length>0?e.slice(0,3).join(` `):null}}catch{return e.length<=40?e:null}return null}function kr(e,t){return b`<details class="chip" part="lookup">
    <summary>
      <svg width="13" height="13" viewBox="0 0 16 16" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round"><path d="M3 4h10M3 8h10M3 12h6"/></svg>
      ${Dr(t.tool,Or(t.args))}
      ${t.outcome?b`<span class="outcome">→ ${t.outcome}</span>`:C}
      <span class=${t.ok?`ok`:`no`} aria-label=${e.t(t.ok?`lookup.ok`:`lookup.no`)}>${t.ok?`✓`:`✕`}</span>
    </summary>
    ${t.args?b`<div class="lookup-part"><p class="eyebrow">${e.t(`run.sent`)}</p>${_r(e,t.args)}</div>`:C}
    ${t.result===null?C:b`<div class="lookup-part"><p class="eyebrow">${e.t(`run.exact`)}</p>${_r(e,t.result)}${t.fullStored?b`<p class="muted" part="full-stored">${e.t(`run.fullStored`)}</p>`:C}</div>`}
  </details>`}function Ar(e,t){if(!t)return null;try{let n=JSON.parse(t);if(Array.isArray(n))return e.t(n.length===1?`lookup.rows.one`:`lookup.rows`,{n:n.length});if(n&&typeof n==`object`){let t=Object.keys(n).length;return e.t(t===1?`lookup.fields.one`:`lookup.fields`,{n:t})}}catch{}return null}var X=o`
  /* The icons' parts by class, not style="" (a strict style-src blocks inline styles; the console sends one). */
  .i-m {
    stroke: var(--_muted);
  }
  .i-dash {
    stroke-dasharray: 4 7;
  }
  .i-ink {
    fill: currentColor;
    stroke: none;
  }
  .i-bg {
    fill: var(--_bg);
    stroke: currentColor;
  }
  .i-acc {
    fill: var(--_accent);
    stroke: none;
  }
  .i-wash {
    fill: var(--_voice-bg);
    stroke: none;
  }
  .stage {
    color: var(--_accent);
    flex: none;
  }
  .empty-state {
    display: grid;
    justify-items: center;
    text-align: center;
    gap: 8px;
    padding: 26px 16px;
    color: var(--_accent);
  }
  .empty-state .empty-h {
    margin: 0;
    font-weight: 400;
    font-size: var(--_empty);
    line-height: 1.25;
    font-family: var(--_voice);
    color: var(--_ink);
  }
  .empty-state .empty-l {
    margin: 0;
    font-size: var(--_sm);
    color: var(--_muted);
    max-width: 30em;
  }
  .call {
    display: inline-flex;
    max-width: 100%;
    flex-wrap: wrap;
    gap: 4px 6px;
    align-items: center;
    padding: 2px 7px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    background: var(--_bg);
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_ink);
    overflow-wrap: anywhere;
  }
  .call .fn,
  .call .arg {
    white-space: nowrap;
    overflow: hidden;
    text-overflow: ellipsis;
  }
  .call .arg {
    flex: 1 1 8ch;
  }
  .call .fn {
    color: var(--_accent);
  }
  details.chip {
    border: 1px solid var(--_line);
    /* Half a single row stays round without stretching around wrapped calls. */
    border-radius: min(var(--_radius-chip), 17px);
    background: var(--_soft);
    font-size: var(--_xs);
    line-height: 1.4;
    max-width: 100%;
  }
  details.chip[open] {
    border-radius: var(--_radius);
    flex-basis: 100%;
  }
  details.chip summary {
    list-style: none;
    cursor: pointer;
    padding: 4px 12px 4px 8px;
    display: flex;
    gap: 8px;
    align-items: center;
    flex-wrap: wrap;
    min-height: 32px;
    border-radius: inherit;
  }
  details.chip summary::-webkit-details-marker {
    display: none;
  }
  details.chip summary > svg {
    color: var(--_muted);
    flex: none;
  }
  details.chip .outcome {
    color: var(--_muted);
    font-family: var(--_mono);
  }
  details.chip .ok {
    color: var(--_add);
  }
  details.chip .no {
    color: var(--_danger);
  }
  details.chip .lookup-part {
    padding: 0 12px 8px;
  }
  details.chip .lookup-part .eyebrow {
    margin: 4px 0;
  }
  details.chip pre,
  details.chip details.exact pre {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.5;
    font-family: var(--_mono);
    color: var(--_muted);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  details.chip details.exact summary {
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
    cursor: pointer;
    padding: 4px 0;
  }
`;function Z(e){return e.outOfDate?`out-of-date`:e.status}function jr(e,t){let n=`status.${t}`,r=e(n);return r===n?t.replace(/-/g,` `):r}function Mr(e,t){let n=Z(t);return n===`waiting`&&t.can?.approve?e(`status.waiting.you`):jr(e,n)}function Nr(e,t){let n=Z(t),r=Mr(e,t),i=xr(n);return b`<span class="pill" part="status" data-status=${n}>${i?br(i,`pill`):C}${r}</span>`}function Pr(e,t){return e(t===`applied`||t===`taken-back`?`diff.did`:t===`waiting`||t===`proposed`||t===`approved`?`diff.will`:`diff.would`)}function Fr(e){return e===`waiting`||e===`proposed`||e===`approved`}var Ir=28;function Lr(e,t){return q(t,e.find(e=>e.entity===t)?.entityLabel).toLowerCase()}function Rr(e,t,n){let r=K(e,t,n);return t.type!==`masked`||n===null?r:b`<span class="hidden" part="masked" title=${e.t(`diff.masked`)}><span aria-hidden="true">${r}</span><span class="vh">${e.t(`diff.masked`)}</span></span>`}function zr(e){return e.notice!==null&&e.notice!==``}var Br=/* @__PURE__ */ new WeakMap,Vr=0,Hr=e=>Br.get(e)??(Br.set(e,`tech-${++Vr}`),Br.get(e));function Ur(e,t,n){let r=n||zr(t)&&!n?0:t.fields.filter(e=>e.technical).length;if(r===0)return C;let i=Hr(t);return b`<tr class="tech-toggle" part="tech-fields"><td colspan="3"><button type="button" class="linkish" part="tech-toggle" aria-expanded="false" @click=${e=>{let t=e.currentTarget,n=t.getAttribute(`aria-expanded`)!==`true`;t.setAttribute(`aria-expanded`,n?`true`:`false`),t.closest(`tbody`)?.querySelectorAll(`tr[data-tech="${i}"]`).forEach(e=>e.hidden=!n)}}>${r===1?e.t(`diff.technical.fields.one`):e.t(`diff.technical.fields.many`,{n:r})}</button></td></tr>`}function Wr(e,t,n,r,i){let{t:a}=e;return b`<tbody class="rec" data-kind=${t.kind} ?hidden=${i?.hidden===!0} id=${i?.id??C} data-fold=${i?.fold??C}>
          <tr class="rowhead">
            <th scope="rowgroup" colspan="3">${t.displayName&&t.kind!==`added`?b`${t.displayName} <span class="key" part="key">#${V(t.key).join(` · `)}</span>`:or(e,t,V)}</th>
          </tr>
          ${t.notice&&!r?b`<tr class="notice" part="notice">
                <td colspan="3">${t.notice}</td>
              </tr>`:C}
          ${r&&t.payload!==null?b`<tr class="notice" part="payload-row">
                <td colspan="3"><details part="payload"><summary>${a(`diff.payload`)}</summary><pre>${t.payload}</pre></details></td>
              </tr>`:C}
          ${Ur(e,t,r)}
          ${(zr(t)&&!r?[]:t.fields).map(i=>{let o=K(e,i,i.before),s=K(e,i,i.after);return b`<tr part="diff-row" data-type=${i.type??`unknown`} ?hidden=${i.technical&&!r} data-tech=${i.technical&&!r?Hr(t):C}>
              <th scope="row" class="fld">${ar(i)}</th>
              <td part="before" class=${`${i.before===null?`none`:`was`}${o.length>Ir?` long`:``}`}>
                <span class="vh">${a(`diff.before.sr`)} </span>${Rr(e,i,i.before)}
                ${i.now===void 0?C:b`<span class="now-value" part="now" data-now
                      >${i.type===`masked`?a(`diff.now.masked`):a(`diff.now`,{value:K(e,i,i.now??null)})}</span
                    >`}
              </td>
              <td part="after" class=${`${i.after===null?`none`:`is`}${s.length>Ir?` long`:``}`}>
                <span class="vh">${a(`diff.after.sr`)} </span>${Rr(e,i,i.after)}
                ${i.ref?b`<span class="muted ref">(${a(`diff.ref`,{entity:Lr(n,i.ref)})})</span>`:C}
              </td>
            </tr>`})}
        </tbody>`}var Gr=0;function Kr(e,t){let n=/* @__PURE__ */ new Map;for(let e of t){let t=`${e.technical?`technical`:`stamped`}|${e.entityLabel??e.entity}`;n.set(t,[...n.get(t)??[],e])}return[...n].map(([t,n])=>{let r=t.slice(0,t.indexOf(`|`)),i=t.slice(t.indexOf(`|`)+1),a=`stamped-fold-${++Gr}`,o=n.length===1,s=o?{entity:i}:{n:n.length,entity:i},c=r===`technical`?e.t(o?`diff.technical.one`:`diff.technical.many`,s):e.t(o?`diff.stamped.one`:`diff.stamped.many`,s);return b`<tbody class="stamped-fold" part="stamped-fold">
        <tr><td colspan="3"><button type="button" class="linkish" part="stamped-toggle" aria-expanded="false" aria-controls=${n.map((e,t)=>`${a}-${t}`).join(` `)} @click=${e=>{let t=e.currentTarget,n=t.getAttribute(`aria-expanded`)!==`true`;t.setAttribute(`aria-expanded`,n?`true`:`false`),t.closest(`table`)?.querySelectorAll(`tbody[data-fold="${a}"]`).forEach(e=>e.hidden=!n)}}>${c}</button></td></tr>
      </tbody>
      ${n.map((t,n)=>Wr(e,t,[t],!1,{hidden:!0,id:`${a}-${n}`,fold:a}))}`})}function qr(e,t,n,r=!1){let{t:i}=e,a=r?[]:t.filter(e=>e.stampedOnly||e.technical),o=t.filter(e=>!a.includes(e));return b`<div class="scroll">
    <table class="diff" part="diff">
      <caption class="vh">${n}</caption>
      <thead>
        <tr>
          <th scope="col">${i(`diff.field`)}</th>
          <th scope="col">${i(`diff.before`)}</th>
          <th scope="col">${i(`diff.after`)}</th>
        </tr>
      </thead>
      ${o.map(n=>Wr(e,n,t,r))}
      ${Kr(e,a)}
    </table>
  </div>`}function Jr(e,t,n){if(t.effects.length===0)return C;let{t:r}=e,i=t.status===`applied`||t.status===`taken-back`,a=i?r(`effects.did`):Fr(t.status)?r(`effects.will`):r(`effects.not`);return b`<section class="effects" part="effects" data-sent=${i?`yes`:Fr(t.status)?`planned`:`no`}>
    <div role="heading" aria-level=${n} class="sub">${a}</div>
    <ul>
      ${t.effects.map(e=>b`<li>${e.text||e.kind}</li>`)}
    </ul>
    ${t.deliveryNote?b`<p class="reason" part="delivery-note">${t.deliveryNote}</p>`:C}
  </section>`}function Yr(e,t,n){let r=Z(t),i=[];if(r===`waiting`){let n=Math.max(1,t.requiredApprovals-t.approvals);if(t.can.approve){i.push(e(`status.waiting.you`)),i.push(t.requiredApprovals<=1?e(`line.needed.one`):e(`line.count`,{given:t.approvals,required:t.requiredApprovals}));let r=t.whyYou?`line.policy.${t.whyYou.code}`:null;r&&e(r)!==r&&i.push(e(r)),n===1&&t.appliesOnApprove&&i.push(e(`line.applies-now`))}else{let r=t.approverNames?.filter(e=>e!==t.author.person)??[];i.push(r.length>0?e(`line.waiting-for`,{names:r.join(e(`line.or`))}):Mr(e,t)),i.push(e(n===1?`line.more.one`:`line.more.many`,{n}))}}else i.push(Mr(e,t)),n&&i.push(n);let[a,...o]=i;return b`<p class="status-line" part="status-line" data-status=${r}><span class="pill" part="status" data-status=${r}>${a}</span>${o.map((e,i)=>b`<span class="sep" aria-hidden="true"> · </span>${r!==`waiting`&&n&&i===o.length-1?b`<span class="said" part="reason" data-status=${t.status}>${e}</span>`:b`<span>${e}</span>`}`)}</p>`}function Xr(e,t,n){return t.decisions.length===0?C:b`<section class="approvals" part="decisions">
    <div role="heading" aria-level=${n} class="sub">${e(`decision.heading`)}</div>
    <ul class="decisions">
      ${t.decisions.map(t=>b`<li data-decision=${t.decision}>
          <span class=${t.decision===`approve`?`ok`:`no`} aria-hidden="true">${t.decision===`approve`?`✓`:`✕`}</span>
          ${e(t.decision===`approve`?`decision.approve`:`decision.reject`,{by:t.by})}${t.askedQuestions>0?b` · ${e(t.askedQuestions===1?`decision.asked.one`:`decision.asked.many`,{n:t.askedQuestions})}`:C}${t.selfApprovalInDevelopment?b` · <span class="self-approval" part="self-approval">${e(`decision.self-approval`)}</span>`:C}
          ${t.at?b`<time class="muted" datetime=${t.at}>${Q(t.at)}</time>`:C}
          ${t.reason?b`<span class="muted">${e(`reason.label`)}</span> <q class="why-not">${t.reason}</q>`:C}
        </li>`)}
    </ul>
  </section>`}function Zr(e,t){let n=t.records.filter(e=>!zr(e)&&!e.stampedOnly),r=n.find(e=>e.kind===`modified`&&e.fields.length>0)??n.find(e=>e.fields.length>0),i=r?.fields.find(e=>e.after!==null||e.before!==null);if(!r||!i)return C;let a=i.before===null?null:K(e,i,i.before);return b`<p class="diff-line" part="diff-line"><span class="fld">${ar(i)}</span> ${a===null?C:b`<span class="was">${a}</span> → `}<span class="is">${K(e,i,i.after)}</span></p>`}function Q(e){return ir(e)??``}var Qr=/* @__PURE__ */ new Map;function $r(e){let t=`${e.script}|${e.element}`,n=Qr.get(t);return n||(n=(async()=>{try{let t=new URL(e.script,location.href);return t.origin!==location.origin||!/^[a-z][a-z0-9]*(-[a-z0-9]+)+$/.test(e.element)?!1:(await import(
/* @vite-ignore */
t.href),customElements.get(e.element)!==void 0)}catch{return!1}})(),Qr.set(t,n)),n}function ei(e,t){let n=Z(t),r=e=>[...t.decisions].reverse().find(t=>t.decision===e)??null,i=Math.max(1,t.requiredApprovals-t.approvals);switch(n){case`out-of-date`:case`stale`:return{text:e(`sentence.out-of-date`),tone:`warn`};case`waiting`:return t.can.approve?{text:e(`sentence.yours`),tone:`wait`}:t.can.withdraw?{text:e(i===1?`sentence.mine.one`:`sentence.mine.many`,{n:i}),tone:`wait`}:{text:e(i===1?`sentence.waiting.one`:`sentence.waiting.many`,{n:i}),tone:`wait`};case`approved`:{let t=r(`approve`);return{text:t?e(`sentence.approved.by`,{by:t.by}):e(`sentence.approved`),tone:`ok`}}case`applied`:{let t=r(`approve`);return{text:t?e(`sentence.applied.by`,{by:t.by}):e(`sentence.applied`),tone:`ok`}}case`rejected`:{let t=r(`reject`);return t?{text:t.reason?e(`sentence.rejected.why`,{by:t.by,reason:t.reason}):e(`sentence.rejected.by`,{by:t.by}),tone:`no`}:{text:e(`sentence.rejected`),tone:`no`}}case`withdrawn`:return{text:e(`sentence.withdrawn`),tone:`no`};case`expired`:return{text:e(`sentence.expired`),tone:`no`};case`failed`:return{text:e(`sentence.failed`),tone:`no`};case`taken-back`:return{text:e(`sentence.taken-back`),tone:`no`};default:return{text:e(`status.${n}`),tone:`wait`}}}function ti(e){let t=/* @__PURE__ */ new Map;for(let n of e.instructions)t.set(n.source,[...t.get(n.source)??[],n]);return[...t]}var ni=(e,t)=>e.extensions.find(e=>e.cardSource===t&&e.cardElement);function ri(e,t){let n=ti(t).map(([n,r])=>{let i=ni(e,n);if(!i||!e.extensionReady(i))return C;let a=document.createElement(i.cardElement);return a.setAttribute(`change-id`,t.id),a.refs=r,b`<div class="instructions-slot" part="instructions-slot" data-source=${n}>${a}</div>`});return n.some(e=>e!==C)?b`${n}`:C}function ii(e,t){let n=ti(t).filter(([t])=>!ni(e,t));if(n.length===0)return null;let r=n.reduce((e,[,t])=>e+t.length,0);return e.t(r===1?`instructions.neutral.one`:`instructions.neutral.many`,{n:r,list:n.map(([e])=>e).join(`, `)})}function ai(e,t){if(t.status!==`waiting`||t.samePending.length===0||!t.samePendingText)return C;let n=e.server(t.samePendingText),r=String(t.samePendingText.params?.link??``),i=r?n.indexOf(r):-1,a=t.samePending[0].id,o=b`<button type="button" class="linkish" part="same-pending-link" @click=${()=>e.openChange(a)}>${i>=0?r:n}</button>`;return b`<p class="note warn same" role="note" part="same-pending" data-same-pending>${i>=0?b`${n.slice(0,i)}${o}${n.slice(i+r.length)}`:o}</p>`}function oi(e,t){return t===`offline`?b`<p class="banner" role="status">${e.t(`connection.offline`)}</p>`:t===`reconnecting`?b`<p class="banner" role="status">${e.t(`connection.reconnecting`)}</p>`:C}var si=/* @__PURE__ */ new Set;function ci(e,t){return t.summary?b`<p class="why-line" part="summary">${t.summary}</p>`:t.detail===`own`?(si.has(t.action)||(si.add(t.action),console.warn(`[vetoable] change ${t.id} (${t.action}) has no reason: pass a free-text reason argument when proposing, so approvers see why it was asked for.`)),b`<p class="why-line hint" part="summary" data-missing>${e.t(`card.no-reason`)}</p>`):C}function li(e,t,n=!1,r=!1){let{t:i}=e;return b`<header class="head">
    <div id="title" class="title" part="title" role="heading" aria-level=${e.level}>${pr(e,t)}</div>
    ${n?C:ci(e,t)}
    <div class="meta">
      ${(()=>{let e=t.createdAt?b`&nbsp;<span class="when" aria-hidden="true">·&nbsp;${Y(t.createdAt,!0)}</span><span class="vh">&nbsp;${i(`asked.at`,{when:Q(t.createdAt)})}</span>`:C;return b`<span class="piece">${i(`asked.by`)} <b>${t.author.person}</b>${t.author.via?C:e}</span>
          ${t.author.via?b`<span class="piece">${i(`asked.through`)} <span class="spark" role="img" aria-label=${i(`ai.badge.label`)}>✦</span> <b>${t.author.via}</b>${e}</span>`:C}`})()}
    </div>
    ${n?b`${(()=>{let n=ur(e,t);return n?b`<p class="compact-line">${fr(n,`reason-text`)}</p>`:C})()} ${Zr(e,t)}`:C}
    ${r?(()=>{let e=ei(i,t);return b`<p class="status-line" part="status-sentence" data-tone=${e.tone}>${e.text}</p>`})():C}
    ${ai(e,t)}
  </header>`}function ui(e,t){let{t:n}=e,r=t.agentWork;if(!r&&!t.runId)return C;let i=[];if(r){let e=`agentWork.${r.startedBy}`;i.push(n(e)===e?r.startedBy:n(e)),r.steps!==null&&i.push(n(r.steps===1?`agentWork.steps.one`:`agentWork.steps.many`,{n:r.steps})),r.entitiesRead.length>0&&i.push(n(`agentWork.read`,{list:r.entitiesRead.join(`, `)})),r.tools.length>0&&i.push(n(`agentWork.used`,{list:r.tools.join(`, `)})),r.refused&&i.push(n(`agentWork.refused`))}return b`<p class="agent-work" part="agent-work">
    ${i.length>0?b`<span class="muted" data-refused=${r?.refused?`yes`:`no`}>${i.join(` · `)}</span>`:C}
    ${t.runId?b`<button type="button" class="linkish" part="run-link" aria-expanded=${e.runOpen?`true`:`false`} @click=${()=>e.openRun(t.runId)}>${e.runOpen?n(`more.run.hide`):n(`card.run`)}</button>`:C}
  </p>
  ${t.runId&&e.runOpen?b`<vetoable-agent-run class="steps-here" part="run" run-id=${t.runId} heading-level=${e.subLevel}></vetoable-agent-run>`:C}`}function di(e,t){if(t.status===`waiting`)return null;let n=`explain.${t.status}`,r=t.statusReason?e.server(t.statusReason):e.t(n);return r===n?null:r}function fi(e,t){return Yr(e.t,t,di(e,t))}function pi(e){let t=e.currentTarget;t.open&&(t.querySelector(`:scope > :not(summary)`)??t).scrollIntoView({block:`nearest`,behavior:`smooth`})}function mi(e,t,n=!0){let r=ui(e,t),i=ii(e,t),a=[...new Set(t.effects.map(e=>e.kind))],o=t.records.filter(zr);if(r===C&&i===null&&a.length===0&&o.length===0)return C;let s=b`<div class="more-inside">${r}${i?b`<p class="muted" part="instructions">${i}</p>`:C}
    ${a.length>0?b`<p class="codes" part="codes"><span class="muted">${e.t(`more.codes`)}:</span> ${a.map(e=>b`<code>${e}</code> `)}</p>`:C}
    ${o.length>0?b`<div class="log-rows" part="log-rows"><p class="muted">${e.t(`more.log`)}</p>${qr(e,o,e.t(`more.log`),!0)}</div>`:C}</div>`;return n?b`<details class="more" part="more" @toggle=${pi}><summary>${e.t(`card.details`)} ▸</summary>${s}</details>`:b`<div class="more" part="more">${s}</div>`}function hi(e,t){let{t:n}=e,r=Pr(n,t.status),i=t.can.revert&&!t.canTakeBack&&t.noTakeBack?e.server(t.noTakeBack):null;return b`${t.isTrial?b`<p class="note" role="note" part="trial-note" data-trial><span class="pill trial">${n(`badge.trial`)}</span> ${t.trialNote?e.server(t.trialNote):n(`trial.no-apply`)}</p>`:C}${t.outOfDate?b`<p class="note warn" role="note" data-out-of-date>${n(`out-of-date`)}</p>`:C}
    <div class="sub" role="heading" aria-level=${e.subLevel}>${r}</div>
    ${qr(e,t.records,r)} ${t.hasHiddenChanges?b`<p class="hidden-note">${n(`diff.hidden`)}</p>`:C}
    ${Jr(e,t,e.subLevel)} ${Xr(n,t,e.subLevel)}
    ${ri(e,t)}
    ${i?b`<p class="reason" part="no-take-back">${i}</p>`:C}`}function gi(e){let t=e.trim().split(/\s+/).filter(Boolean);return((t[0]?.[0]??``)+(t.length>1?t[t.length-1][0]:``)).toUpperCase()||`?`}function _i(e){let t=[];for(let n of e){let e=t[t.length-1];if(n.kind===`call`||n.kind===`result`){let r=e?.kind===`lookups`?e:null,i=r??{kind:`lookups`,calls:[],at:n.at};r||t.push(i);let a=i.calls[i.calls.length-1];n.kind===`result`&&a&&a.result===null&&(a.call?.name??null)===(n.name??null)?a.result=n:i.calls.push(n.kind===`call`?{call:n,result:null,refused:!1}:{call:null,result:n,refused:!1})}else if(n.kind===`message`){let r=n.role===`user`?`person`:`ai`;t.push({kind:r,step:n,first:!e||e.kind!==`person`&&e.kind!==`ai`||e.kind!==r})}else if(n.kind===`refused`||n.kind===`proposed`){let r=e?.kind===`lookups`?e.calls[e.calls.length-1]:void 0;n.kind===`refused`&&r&&r.result===null&&(r.call?.name??null)===(n.name??null)&&(r.result=n,r.refused=!0),t.push({kind:n.kind===`refused`?`refused`:`proposed`,step:n})}else t.push({kind:`notice`,step:n})}return t}function vi(e,t){let{w:n}=e,r=e.proposal(t);return r===`hidden`?b`<span class="muted">${n.t(`run.proposed.hidden`)}</span>`:r===`loading`?b`<span class="muted">${n.t(`run.proposed.loading`)}</span>`:b`<button type="button" class="linkish change-title" part="run-change" @click=${()=>e.open(t)}>${J(n,r,V)}</button>
    ${Nr(n.t,r)}`}var yi=`✦`;function bi(e,t){let{w:n,run:r}=e;switch(t.kind){case`person`:{let e=r.actingForName??n.t(`run.you`);return b`<li class="step" data-kind="message" data-role="user" part="step step-user">
        <span class="dot person" aria-hidden="true">${gi(e)}</span>
        <div class="body">
          <p class="who"><b>${e}</b> ${Y(t.step.at,`clock`)}</p>
          <p class="human"><span class="vh">${n.t(`run.wrote`,{who:e})}: </span>${t.step.text??``}</p>
        </div>
      </li>`}case`ai`:return b`<li class="step" data-kind="message" data-role="assistant" part="step step-assistant" data-first=${t.first?`yes`:`no`}>
        <span class="dot ai" aria-hidden="true">${yi}</span>
        <div class="body">
          ${t.first?b`<p class="who"><b>${r.agentName}</b> <span class="ai" role="img" aria-label=${n.t(`ai.badge.label`)}>${n.t(`ai.badge`)}</span> ${Y(t.step.at,`clock`)}</p>`:b`<p class="who vh">${n.t(`run.wrote`,{who:r.agentName})}</p>`}
          <p class="voice">${t.step.text??``}</p>
        </div>
      </li>`;case`lookups`:{let e=t.calls.length;return b`<li class="step lookups" data-kind="lookups" part="step step-lookups">
        <span class="dot ring" aria-hidden="true"></span>
        <div class="body">
          <p class="who">${n.t(e===1?`run.lookups.one`:`run.lookups`,{n:e})} ${Y(t.at,`clock`)}</p>
          <div class="chips">
            ${t.calls.map(e=>{let t=e.call??e.result;return kr(n,{tool:t.name??`?`,args:e.call?.arguments??null,result:e.result?.result??null,ok:!e.refused,outcome:e.refused?null:Ar(n,e.result?.result??null),fullStored:e.result?.fullResultStored===!0})})}
          </div>
        </div>
      </li>`}case`refused`:return b`<li class="step refused" data-kind="refused" part="step">
        <span class="dot no" aria-hidden="true">✕</span>
        <div class="body">
          <p class="rule">${n.t(`run.refused`,{text:t.step.text??``})} ${Y(t.step.at,`clock`)}</p>
        </div>
      </li>`;case`proposed`:return b`<li class="step proposed" data-kind="proposed" part="step">
        <span class="dot stage-dot" aria-hidden="true">${br(`propose`,`line`)}</span>
        <div class="body">
          <p class="who">${n.t(`run.proposed`)} ${Y(t.step.at,`clock`)}</p>
          <div class="change-line">${t.step.changeSetId?vi(e,t.step.changeSetId):C}</div>
        </div>
      </li>`;default:return b`<li class="step notice" data-kind=${t.step.kind} part="step">
        <span class="dot ring" aria-hidden="true"></span>
        <div class="body"><p class="who">${t.step.text??t.step.kind} ${Y(t.step.at,`clock`)}</p></div>
      </li>`}}function xi(e,t){let n=t.agentName;return t.actingForName?e.t(`runs.for`,{agent:n,person:t.actingForName}):e.t(`runs.alone`,{agent:n})}function Si(e,t){if(/^vetoable:/i.test(t.actor))return e.t(`actor.system`);let n=t.actorAgent??Je(t.actor).via,r=t.actorName&&t.actorName!==t.actor?t.actorName:Je(t.actor).person;return n?e.t(`actor.via`,{person:r,agent:n}):r}function Ci(e,t){let n=`event.${t}`,r=e.t(n);return r===n?t:r}var wi=/* @__PURE__ */ new Set([`Asked`,`Answered`]);function Ti(e){let t=[];for(let n of e){let e=t.at(-1),r=wi.has(n.event);if(r&&e?.kind===`questions`&&e.entries[0].changeSetId===n.changeSetId)e.entries.push(n),n.event===`Asked`&&e.asked++;else if(r&&e?.kind===`entry`&&wi.has(e.e.event)&&e.e.changeSetId===n.changeSetId){let r=[e.e,n];t[t.length-1]={kind:`questions`,entries:r,asked:r.filter(e=>e.event===`Asked`).length}}else t.push({kind:`entry`,e:n})}return t}function Ei(e,t,n,r,i=!1){let a=new Map(n?.entries.map(e=>[e.seq,e.state])??[]);for(let e of n?.problems??[])e.seq!=null&&a.set(e.seq,`broken`);let o=n&&!n.intact?n.firstBroken:null;if(o!=null)for(let e of t)e.seq>o&&!a.has(e.seq)&&a.set(e.seq,`unchecked`);let s=(t,n)=>{let i=a.get(t.seq);return b`<li part="journal-entry" tabindex=${n===0?0:-1} data-state=${i??C} data-masked=${t.masked?`yes`:C}>
        ${Di(t)}
        <span class="line">
          <span><span class="who">${Si(e,t)}</span> <span class="what">${t.sentence??Ci(e,t.event)}</span>${t.package?b` <span class="muted" part="package">· ${t.package}</span>`:C}</span>
          ${i?b`<span class="state">${e.t(`journal.state.${i}`)}</span>`:C}
          <span class="seq"
            >${e.t(`journal.seq`,{seq:t.seq})} ·
            ${t.masked?b`<span class="pill hidden" data-status="hidden" part="journal-hidden">${e.t(`journal.hidden`)}</span>`:b`<span title=${t.hash}>${e.t(`journal.hash`,{hash:t.hash.slice(-8)})}</span>`}</span
          >
          ${r?b`<button type="button" class="linkish change" part="journal-change" aria-label=${e.t(`audit.open`)} @click=${()=>r(t.changeSetId)}>
                ${e.t(`audit.change.short`,{id:t.changeSetId.slice(0,8)})}
              </button>`:C}
        </span>
        ${Y(t.at)}
      </li>`};return b`<ol class="journal" part="journal" @keydown=${Oi}>
    ${(i?Ti(t):t.map(e=>({kind:`entry`,e}))).map((t,n)=>{if(t.kind===`entry`)return s(t.e,n);let i=t.entries[0],o=t.entries.map(e=>a.get(e.seq)).filter(e=>!!e),c=o.find(e=>e!==`ok`),l=c??(o.length===t.entries.length?`ok`:void 0),u=`${t.entries[0].seq}–${t.entries.at(-1).seq}`;return b`<li part="journal-entry journal-group" tabindex=${n===0?0:-1} data-state=${l??C}>
        <span class="ic" aria-hidden="true">${gi(i.actorName||i.actor)}</span>
        <span class="line">
          <details class="group" ?open=${!!c}>
            <summary><span class="what">${e.t(t.asked===1?`journal.questions.one`:`journal.questions.many`,{n:t.asked})}</span>
              <span class="seq">${e.t(`journal.seqs`,{seqs:u})}</span></summary>
            <ol class="journal inner">${t.entries.map(e=>s(e,1))}</ol>
          </details>
          ${l?b`<span class="state">${e.t(`journal.state.${l}`)}</span>`:C}
          ${r?b`<button type="button" class="linkish change" part="journal-change" aria-label=${e.t(`audit.open`)} @click=${()=>r(i.changeSetId)}>
                ${e.t(`audit.change.short`,{id:i.changeSetId.slice(0,8)})}
              </button>`:C}
        </span>
        ${Y(t.entries.at(-1).at)}
      </li>`})}
  </ol>`}function Di(e){let t=e.event===`Proposed`?`propose`:e.event===`Applied`?`apply`:e.event===`Reverted`?`undo`:null;return t?b`<span class="ic stage-ic" aria-hidden="true">${br(t,`head`)}</span>`:e.actorAgent||/via agent:/i.test(e.actor)?b`<span class="ic ai-ic" aria-hidden="true">✦</span>`:b`<span class="ic" aria-hidden="true">${gi(e.actorName||e.actor)}</span>`}function Oi(e){if(e.ctrlKey||e.altKey||e.metaKey)return;let t=e.key.toLowerCase();if(t!==`j`&&t!==`k`)return;let n=e.composedPath()[0]?.closest?.(`li[part~=journal-entry]`);if(!n||e.composedPath()[0]!==n)return;let r=[...e.currentTarget.querySelectorAll(`li[part~=journal-entry]`)].filter(e=>!e.parentElement?.closest(`details:not([open])`)),i=r.indexOf(n);if(i<0)return;let a=r[Math.max(0,Math.min(r.length-1,i+(t===`j`?1:-1)))];e.preventDefault(),n.tabIndex=-1,a.tabIndex=0,a.focus()}function ki(e,t){let n=t.intact?e.t(t.checked===1?`verify.intact.one`:`verify.intact.many`,{n:t.checked}):t.firstBroken===null?e.t(`verify.differs`):e.t(`verify.broken`,{seq:t.firstBroken});return b`<div class="verify" part="verify" role="status" data-intact=${t.intact?`yes`:`no`}>
    <p>${n}</p>
    ${t.problems.length>0?b`<ul>
          ${t.problems.map(t=>{let n=`verify.problem.${t.code}`,r=e.t(n,{seq:t.seq??`?`});return b`<li>${r===n?t.text:r}</li>`})}
        </ul>`:C}
  </div>`}var Ai=o`
  /* One suggestion's questions, folded (rehearsal 3): a quiet summary; open, its entries as they are, indented. */
  .journal .group > summary {
    cursor: pointer;
    list-style-position: inside;
  }
  .journal .group > summary .seq {
    margin-left: 6px;
  }
  .journal .journal.inner {
    margin-top: 6px;
  }
  .journal {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .journal li {
    display: grid;
    grid-template-columns: 22px minmax(0, 1fr) auto;
    gap: 12px;
    align-items: start;
    padding: 8px 12px;
    border-radius: var(--_radius-code);
    font-size: var(--_sm);
  }
  .journal li:hover {
    background: var(--_soft);
  }
  .journal li:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: -2px;
  }
  .journal .ic {
    width: 22px;
    height: 22px;
    border-radius: var(--_radius-code);
    display: grid;
    place-items: center;
    background: var(--_soft);
    color: var(--_muted);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .journal .ic.ai-ic {
    background: var(--_voice-bg);
    color: var(--_ai);
  }
  .journal .ic.stage-ic {
    background: none;
    color: var(--_accent);
  }
  .journal .line {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 8px;
    align-items: baseline;
    min-width: 0;
  }
  .journal .who {
    font-weight: 600;
  }
  .journal .what {
    color: var(--_muted);
  }
  .journal .seq {
    flex-basis: 100%;
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
  }
  .journal .hidden {
    padding: 2px 6px;
  }
  .journal li[data-state='broken'] {
    box-shadow: inset 3px 0 0 var(--_danger);
    background: color-mix(in srgb, var(--_danger) 6%, transparent);
  }
  .journal li[data-state='broken'] .state {
    color: var(--_danger);
    font-weight: 600;
  }
  .journal li[data-state='unchecked'] .state {
    color: var(--_warn);
    font-weight: 600;
  }
  .journal li[data-state='ok'] .state {
    color: var(--_add);
  }
  .verify {
    margin: 8px 0 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    font-size: var(--_sm);
  }
  .verify[data-intact='yes'] {
    border-color: var(--_add);
    color: var(--_add);
  }
  .verify[data-intact='no'] {
    border-color: var(--_danger);
    color: var(--_danger);
  }
  .verify p {
    margin: 0;
    font-weight: 600;
  }
  .verify ul {
    margin: 4px 0 0;
    padding-left: 22px;
  }
  @container (max-width: 520px) {
    .journal li {
      grid-template-columns: 22px minmax(0, 1fr);
    }
    .journal li > .time {
      grid-column: 2;
    }
  }
`,ji=o`
  .scroll {
    overflow-x: auto;
    padding: 0 26px;
  }
  .diff {
    width: 100%;
    border-collapse: collapse;
    font-size: var(--_sm);
    line-height: 1.5;
  }
  .diff thead th {
    text-align: left;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
    padding: 8px 12px 8px 0;
    border-bottom: 1px solid var(--_line);
  }
  .diff td,
  .diff th.fld {
    padding: 8px 12px 8px 0;
    border-bottom: 1px solid var(--_line);
    text-align: left;
    vertical-align: top;
  }
  .diff th.fld {
    font-weight: 400;
    font-size: var(--_sm);
    line-height: 1.5;
  }
  .diff td {
    white-space: nowrap;
    font-family: var(--_mono);
  }
  .diff td.long {
    white-space: normal;
    min-width: 14em;
  }
  .diff .rowhead th {
    font-weight: 600;
    font-size: var(--_sm);
    line-height: 1.5;
    text-align: left;
    padding: 12px 0 4px;
    border-bottom: 1px solid var(--_line);
  }
  /* The old value of a changed field is neutral - muted and struck - and the new one is highlighted. Red is only for
     values that go away: a record the change deletes (QA pass 6 P21). */
  .diff .was {
    color: var(--_muted);
    text-decoration: line-through;
    text-decoration-thickness: 1px;
  }
  .diff tbody[data-kind='deleted'] .was {
    color: var(--_danger);
  }
  .diff .is {
    color: var(--_add);
  }
  .diff .none {
    color: var(--_muted);
    text-decoration: none;
  }
  .diff .hidden {
    color: var(--_warn);
    letter-spacing: 0.08em;
  }
  .now-value {
    display: inline-flex;
    margin: 4px 0 0;
    padding: 4px 7px;
    border-radius: var(--_radius-code);
    border: 1px solid color-mix(in srgb, var(--_warn) 35%, var(--_line));
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
    color: var(--_warn);
    text-decoration: none;
  }
  .diff td .now-value {
    display: flex;
    width: fit-content;
  }
  .ref {
    font-size: var(--_xs);
    line-height: 1.4;
    margin-left: 4px;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .scroll {
      padding: 0 16px;
    }
    .diff thead {
      position: absolute;
      width: 1px;
      height: 1px;
      overflow: hidden;
      clip-path: inset(50%);
    }
    .diff,
    .diff tbody,
    .diff tr {
      display: block;
    }
    .diff tbody.rec {
      margin: 8px 0;
    }
    .diff .rowhead th {
      display: block;
    }
    .diff tr:not(.rowhead) {
      display: flex;
      flex-wrap: wrap;
      align-items: baseline;
      gap: 4px 8px;
      padding: 8px 0;
      border-bottom: 1px solid var(--_line);
    }
    .diff tr:not(.rowhead) th.fld {
      padding: 0;
      border: 0;
    }
    .diff tr:not(.rowhead) th.fld::after {
      content: ':';
    }
    .diff td,
    .diff td.long {
      padding: 0;
      border: 0;
      white-space: normal;
      min-width: 0;
      overflow-wrap: anywhere;
    }
    .diff td.is::before {
      content: '→ ';
      color: var(--_muted);
    }
    .sub,
    .progress,
    .nothing-yet,
    .actions,
    .reject-form,
    .effects ul,
    .decisions {
      padding-left: 16px;
      padding-right: 16px;
    }
    .note,
    .reason,
    .hidden-note,
    .alert {
      margin-left: 16px;
      margin-right: 16px;
    }
    .compact-body > summary {
      padding: 0 16px;
    }
    .actions {
      flex-direction: column;
    }
    .actions .btn {
      width: 100%;
    }
    /* A quiet action (the compact card's Withdraw) stays a link-button: its own width, at the start. */
    .actions .btn.quiet {
      width: auto;
      align-self: flex-start;
    }
    /* The compact card keeps its one action row (polish 6), narrow or not. */
    :host([compact]) .actions {
      flex-direction: row;
      flex-wrap: wrap;
      row-gap: 2px;
    }
  }
`,Mi=o`
  .card {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .card:focus {
    outline: none;
  }
  .card:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .head {
    padding: 22px 26px 12px;
  }
  .head .eyebrow {
    display: flex;
    align-items: center;
    gap: 8px;
    margin: 0;
  }
  .title {
    margin: 8px 0 4px;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
    overflow-wrap: anywhere;
  }
  .why-line {
    margin: 4px 0 8px;
    font-size: var(--_md);
  }
  .why-line.hint {
    font-size: var(--_sm);
    font-style: italic;
    color: var(--_muted);
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: center;
    margin-top: 4px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta b {
    color: var(--_ink);
    font-weight: 600;
  }
  .meta .spark {
    color: var(--_ai);
  }
  .compact-body > summary {
    cursor: pointer;
    min-height: var(--_tap);
    display: flex;
    align-items: center;
    padding: 0 26px;
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_accent);
  }
  .compact-line {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  /* Where it stands, in a sentence (the staff chat): sans, the tone of the status. */
  .status-line {
    margin: 8px 0 0;
    font-size: var(--_md);
    color: var(--_ink);
  }
  .status-line[data-tone='ok'] {
    color: var(--_add-ink, var(--_ink));
  }
  .status-line[data-tone='no'] {
    color: var(--_danger);
  }
  .status-line[data-tone='warn'] {
    color: var(--_warn-ink);
  }
  .agent-work {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 12px;
    align-items: baseline;
    margin: 4px 0 0;
    font-size: var(--_sm);
  }
  .why {
    margin: 12px 0 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
    font-size: var(--_md);
  }
  .note {
    margin: 12px 26px 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    font-size: var(--_md);
  }
  .note.warn {
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
  /* The record's key, quiet: two records may share a name (product map §3). */
  .key {
    font-size: 0.7em;
    font-weight: 400;
    color: var(--_muted);
    font-family: var(--_mono);
  }
  /* Where it stands, once, by the buttons. */
  .card > .status-line {
    margin: 18px 26px 0;
    font-size: var(--_md);
    color: var(--_muted);
    line-height: 1.5;
  }
  /* One sentence by the buttons: its first words are the status, bold, not a second chip. */
  .card > .status-line .pill {
    margin: 0;
    padding: 0;
    border: 0;
    background: none;
    font-size: inherit;
    font-weight: 600;
  }
  .card > .status-line .pill svg {
    display: none;
  }
  .meta .when {
    white-space: nowrap;
  }
  /* The compact card's Withdraw: a quiet link-button, not a full-width button. */
  .btn.quiet {
    width: auto;
    flex: none;
    border-color: transparent;
    background: transparent;
    color: var(--_muted);
    font-weight: 500;
    text-decoration: underline;
    text-underline-offset: 3px;
  }
  .btn.quiet:hover {
    color: var(--_ink);
  }
  .diff-line {
    margin: 6px 0 0;
    font-family: var(--_mono);
    font-size: var(--_sm);
  }
  .diff-line .fld {
    font-family: var(--vt-font, inherit);
    color: var(--_muted);
  }
  .diff-line .was {
    color: var(--_muted);
    text-decoration: line-through;
  }
  .diff-line .is {
    color: var(--_add-ink);
  }
  details.more {
    margin: 14px 26px 18px;
  }
  details.more > summary,
  .compact-body > summary {
    cursor: pointer;
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .more .codes {
    margin: 8px 0 0;
    font-size: var(--_sm);
  }
  .more .codes code {
    font-family: var(--_mono);
    font-size: var(--_xs);
  }
  .steps-here {
    display: block;
    margin: 10px 0 0;
  }
  .head .note.same {
    margin: 10px 0 0;
  }
  .note.same .linkish {
    color: inherit;
    font: inherit;
    text-decoration: underline;
  }
  .sub {
    margin: 0;
    padding: 22px 26px 8px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
  }
  .hidden-note {
    margin: 8px 26px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .effects ul,
  .decisions {
    list-style: none;
    margin: 0;
    padding: 0 26px 8px;
  }
  .effects li {
    padding: 4px 0;
    font-size: var(--_md);
  }
  .effects .kind {
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    letter-spacing: 0.08em;
    text-transform: uppercase;
    color: var(--_muted);
    margin-right: 4px;
  }
  .effects[data-sent='no'] li {
    color: var(--_muted);
    text-decoration: line-through;
    text-decoration-thickness: 1px;
  }
  .reason {
    margin: 12px 26px 0;
    font-weight: 600;
  }
  .reason[data-status='rejected'],
  .reason[data-status='failed'] {
    color: var(--_danger);
  }
  .reason[data-status='stale'] {
    color: var(--_warn);
  }
  .approvals {
    margin-top: 12px;
    border-top: 1px solid var(--_line);
    padding-top: 8px;
  }
  .progress {
    margin: 0;
    padding: 4px 26px 4px;
    font-size: var(--_sm);
  }
  .progress .label {
    font-weight: 600;
  }
  .decisions li {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: baseline;
    padding: 4px 0;
    font-size: var(--_sm);
  }
  .ok {
    color: var(--_add);
    font-weight: 600;
  }
  .no {
    color: var(--_danger);
    font-weight: 600;
  }
  .why-not {
    flex-basis: 100%;
    margin-left: 22px;
    color: var(--_muted);
  }
  .nothing-yet {
    margin: 0;
    padding: 8px 26px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    padding: 22px 26px;
  }
  .reject-form {
    display: grid;
    gap: 8px;
    padding: 16px 26px 0;
  }
  .reject-form label,
  .reject-form p {
    margin: 0;
    font-size: var(--_sm);
    font-weight: 600;
  }
  .reject-form input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_bg);
    color: var(--_ink);
  }
  .reject-form input:focus-visible {
    border-color: var(--_accent);
  }
  .reject-form .actions {
    padding: 4px 0 8px;
  }
  .alert {
    margin: 0 26px 16px;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_danger);
    color: var(--_danger);
    font-weight: 600;
  }
  .alert[data-kind='moved'] {
    border-color: var(--_accent);
    color: var(--_ink);
  }
  .empty {
    padding: var(--_space);
    color: var(--_muted);
  }

  .meta .piece,
  .title .glue {
    white-space: nowrap;
  }
  /* The compact card (in the chat, the assistant): padding 12/14/10, radius 14, a 1 px shadow; the title in the voice
     at 1.2; one row of text actions under a thin rule (polish 5-6). */
  :host([compact]) .card {
    padding: 12px 14px 10px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    box-shadow: 0 1px 2px light-dark(rgb(16 18 22 / 0.05), rgb(0 0 0 / 0.4));
  }
  :host([compact]) .head {
    padding: 0;
  }
  :host([compact]) .title {
    font-family: var(--_voice);
    font-size: var(--_title-compact);
    line-height: 1.25;
  }
  :host([compact]) .title .key {
    font-family: var(--vt-font, inherit);
    font-size: var(--_xs);
  }
  :host([compact]) .meta {
    column-gap: 6px;
    row-gap: 0;
    margin-top: 3px;
    font-size: var(--_xs);
  }
  :host([compact]) .meta b {
    color: var(--_ink);
    font-weight: 600;
  }
  :host([compact]) .diff-line {
    margin-top: 8px;
  }
  :host([compact]) .status-line {
    margin-top: 8px;
    font-size: var(--_sm);
  }
  :host([compact]) .actions {
    align-items: center;
    gap: 12px;
    margin-top: 10px;
    padding: 8px 0 0;
    border-top: 1px solid var(--_line);
    font-size: var(--_sm);
  }
  :host([compact]) .actions .sp {
    flex: 1;
  }
  :host([compact]) .actions .btn.quiet,
  :host([compact]) .more-toggle {
    min-height: 24px;
    padding: 4px 0;
    border: 0;
    background: none;
    color: var(--_ink);
    font: inherit;
    text-decoration: underline;
    text-decoration-color: var(--_line);
    text-underline-offset: 3px;
    cursor: pointer;
  }
  :host([compact]) .more-toggle {
    margin-left: auto; /* at the right of the one row; it wraps only on a phone */
    font-size: var(--_xs);
    color: var(--_muted);
    text-decoration: none;
    white-space: nowrap;
  }
  :host([compact]) .actions .btn.quiet:hover,
  :host([compact]) .more-toggle:hover {
    color: var(--_ink);
    text-decoration-color: var(--_ink);
  }
  :host([compact]) .compact-body {
    margin: 8px -14px 0;
  }
`,Ni=o`
  .history {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .list-head {
    padding: 22px 26px 8px;
  }
  .list-title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .entries {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .entry {
    padding: 16px 26px;
  }
  .entry + .entry {
    border-top: 1px solid var(--_line);
  }
  .entry-head {
    display: grid;
    gap: 4px;
  }
  .entry-head .title {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
    text-decoration: none;
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    align-items: center;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta b {
    color: var(--_ink);
  }
  details {
    margin: 8px 0;
  }
  summary {
    cursor: pointer;
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_accent);
    min-height: 32px;
    display: list-item;
  }
  details .scroll {
    margin-top: 8px;
    padding: 0;
  }
  .journal-head {
    margin: 12px 0 4px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .actions {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    padding: 8px 0 0;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 8px 0;
    color: var(--_danger);
    font-weight: 600;
  }
  .more {
    padding: 12px 26px 22px;
  }
  @container (max-width: 520px) {
    .list-head {
      padding: 16px 16px 8px;
    }
    .list-title {
      font-size: var(--_lg-phone);
    }
    .entry {
      padding: 16px;
    }
    .more {
      padding: 12px 16px 16px;
    }
  }
`,Pi=class extends U{static styles=[G,X,ji,Ai,Ni];static properties={entity:{reflect:!0},recordKey:{attribute:`key`,reflect:!0},limit:{type:Number},items:{state:!0},next:{state:!0},loading:{state:!0},loadingMore:{state:!0},error:{state:!0},gone:{state:!0},verifying:{state:!0},verified:{state:!0}};offLists=null;generation=0;constructor(){super(),this.entity=null,this.recordKey=null,this.limit=20,this.items=[],this.next=null,this.loading=!0,this.loadingMore=!1,this.error=null,this.gone=!1,this.verifying=/* @__PURE__ */ new Set,this.verified=/* @__PURE__ */ new Map}connectedCallback(){super.connectedCallback(),this.offLists=this.api.onListsChanged(()=>void this.refresh())}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null}willUpdate(e){(e.has(`entity`)||e.has(`recordKey`)||e.has(`limit`))&&this.refresh(!0)}get pageSize(){let e=Math.floor(Number(this.limit));return e>=1?Math.min(e,100):20}async refresh(e=!1){let t=++this.generation;if(e&&(this.items=[],this.next=null,this.loading=!0,this.verified=/* @__PURE__ */ new Map),!this.entity||!this.recordKey)this.loading=!1;else try{let e=Math.min(100,Math.max(this.pageSize,this.items.length)),n=await this.api.recordHistory(this.entity,this.recordKey,{limit:e});if(t!==this.generation)return;this.items=n.items,this.next=n.next,this.gone=!1,this.error=null}catch(e){if(t!==this.generation)return;e instanceof R&&e.status===404?this.gone=!0:this.error=this.readErrorText(e)}finally{t===this.generation&&(this.loading=!1)}}async more(){if(!this.next||this.loadingMore||!this.entity||!this.recordKey)return;this.loadingMore=!0;let e=this.generation;try{let t=await this.api.recordHistory(this.entity,this.recordKey,{cursor:this.next,limit:this.pageSize});if(e!==this.generation)return;let n=new Set(this.items.map(e=>e.change.id));this.items=[...this.items,...t.items.filter(e=>!n.has(e.change.id))],this.next=t.next}catch(e){this.error=this.readErrorText(e)}finally{this.loadingMore=!1}}async verify(e){if(this.verifying.has(e))return;this.verifying=/* @__PURE__ */ new Set([...this.verifying,e]);let t;try{t=await this.api.verifyAudit(e)}catch(e){t=this.readErrorText(e)}this.verified=new Map([...this.verified,[e,t]]);let n=new Set(this.verifying);n.delete(e),this.verifying=n}get recordName(){let e=this.entity??``,t=this.items.flatMap(e=>e.change.records).find(t=>t.entity===e)?.entityLabel;return`${e?q(e,t).toLowerCase():``} ${V(this.recordKey??``).join(` · `)}`.trim()}item(e){let t=this.words,n=e.change,r=this.verified.get(n.id),i=this.verifying.has(n.id);return b`<li class="entry" part="history-item">
      <div class="entry-head">
        <button type="button" class="linkish title" @click=${()=>this.openChange({changeId:n.id})}>
          ${J(t,n,V)}
        </button>
        <span class="meta">
          ${Nr(t.t,n)} <span>${t.t(`asked.by`)} <b>${n.author.person}</b></span>
          <time datetime=${n.createdAt}>${Q(n.createdAt)}</time>
        </span>
      </div>
      <details>
        <summary>${t.t(`history.diff`)}</summary>
        ${qr(t,n.records,t.t(`history.diff`))}
      </details>
      <div class="journal-head" role="heading" aria-level=${this.subLevel}>${t.t(`history.journal`)}</div>
      ${Ei(t,e.audit,typeof r==`object`?r:null)}
      <div class="actions">
        <button type="button" class="btn" part="button" ?disabled=${i} @click=${()=>void this.verify(n.id)}>
          ${i?t.t(`history.verify.busy`):t.t(`history.verify`)}
        </button>
      </div>
      ${typeof r==`object`?ki(t,r):typeof r==`string`?b`<p class="alert" role="alert">${r}</p>`:C}
    </li>`}render(){let e=this.t.bind(this);return b`<section class="history" part="history" aria-labelledby="h" aria-busy=${this.loading?`true`:`false`}>
      <header class="list-head">
        <div id="h" class="list-title" role="heading" aria-level=${this.level}>${e(`history.title`,{record:this.recordName})}</div>
      </header>
      ${this.gone?b`<p class="empty" role="status">${e(`error.not-found`)}</p>`:this.loading?b`<p class="empty loading">${e(`loading`)}</p>`:b`${this.error?b`<p class="alert" role="alert">${this.error}</p>`:C}
              ${this.items.length===0&&!this.error?b`<slot name="empty"><p class="empty">${e(`history.empty`)}</p></slot>`:b`<ol class="entries">${this.items.map(e=>this.item(e))}</ol>`}
              ${this.next?b`<div class="more">
                    <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${()=>void this.more()}>
                      ${this.loadingMore?e(`list.more.busy`):e(`list.more`)}
                    </button>
                  </div>`:C}`}
    </section>`}};W(`vetoable-record-history`,Pi);var Fi=0,Ii=``,Li=``;function Ri(){if(Fi++===0){let e=document.documentElement;Ii=e.style.overflow,Li=e.style.scrollbarGutter,e.style.scrollbarGutter=`stable`,e.style.overflow=`hidden`}}function zi(){if(Fi===0||--Fi>0)return;let e=document.documentElement;e.style.overflow=Ii,e.style.scrollbarGutter=Li,e.getAttribute(`style`)===``&&e.removeAttribute(`style`)}var Bi=class extends U{static properties={changeId:{attribute:`change-id`},entity:{},recordKey:{attribute:`record-key`}};static styles=[G,o`
      :host {
        display: contents;
      }
      dialog {
        width: min(760px, calc(100vw - 24px));
        max-height: calc(100vh - 48px);
        padding: 0;
        border: 1px solid var(--_line);
        border-radius: var(--_radius);
        background: var(--_bg);
        color: var(--_ink);
        overflow: auto;
        /* Its end is its own: scrolling past it never moves the page behind. */
        overscroll-behavior: contain;
      }
      dialog::backdrop {
        background: rgb(0 0 0 / 0.45);
      }
      .bar {
        position: sticky;
        top: 0;
        display: flex;
        justify-content: flex-end;
        padding: 8px;
        background: var(--_bg);
        z-index: 1;
      }
      .body {
        padding: 0 var(--_space) var(--_space);
      }
    `];constructor(){super(),this.changeId=null,this.entity=null,this.recordKey=null}locked=!1;firstUpdated(){let e=this.renderRoot.querySelector(`dialog`);e.addEventListener(`close`,()=>{this.release(),this.remove()}),e.showModal(),this.locked||(this.locked=!0,Ri())}disconnectedCallback(){super.disconnectedCallback(),this.release()}release(){this.locked&&(this.locked=!1,zi())}close(){this.renderRoot.querySelector(`dialog`)?.close()}render(){let{t:e}=this.words;return b`<dialog part="dialog" aria-label=${this.changeId?e(`dialog.change`):e(`history.title`,{record:`${this.entity?q(this.entity).toLowerCase():``} ${this.recordKey??``}`.trim()})}>
      <div class="bar">
        <button type="button" class="btn" part="button" @click=${()=>this.close()}>${e(`dialog.close`)}</button>
      </div>
      <div class="body">
        ${this.changeId?b`<vetoable-change change-id=${this.changeId} heading-level="2" theme=${this.theme??C} base-url=${this.baseUrl??C}></vetoable-change>`:b`<vetoable-record-history
              entity=${this.entity??``}
              key=${this.recordKey??``}
              heading-level="2"
              theme=${this.theme??C}
              base-url=${this.baseUrl??C}
            ></vetoable-record-history>`}
      </div>
    </dialog>`}};W(`vetoable-change-dialog`,Bi);var Vi=o`
  /* One tag is a whole approvals area: the list and the chosen change side by side on a wide screen (the change stays
     in view while the list scrolls), the list then the change - with Back - on a narrow one. */
  .wrap {
    display: grid;
    gap: var(--_space);
    align-items: start;
    max-width: 1180px;
  }
  .detail {
    display: grid;
    gap: 8px;
    min-width: 0;
  }
  .back {
    display: none;
    justify-self: start;
  }
  @container (min-width: 760px) {
    .wrap.inline {
      /* A list wide enough that a title never breaks inside a word; the card takes the rest. */
      grid-template-columns: minmax(320px, 380px) minmax(0, 1fr);
    }
    .wrap.inline .detail {
      position: sticky;
      top: 16px;
    }
  }
  @container (max-width: 759px) {
    .wrap.inline:not([data-open]) .detail {
      display: none;
    }
    .wrap.inline[data-open] .list {
      display: none;
    }
    .wrap.inline[data-open] .back {
      display: inline-flex;
    }
  }
  /* The rows sit on the page's own tone, so a dark window reads right on any host page. */
  .list {
    display: grid;
    gap: 12px;
    padding: 16px;
    border-radius: var(--_radius-card);
    background: var(--_page);
  }
  .list-head {
    padding: 0 4px;
  }
  .list-title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .count {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  ul {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    gap: 8px;
  }
  .item {
    display: grid;
    grid-template-columns: 22px minmax(0, 1fr) auto;
    gap: 12px;
    align-items: start;
    width: 100%;
    min-height: var(--_tap);
    padding: 16px 20px;
    border: 1px solid transparent;
    border-radius: 14px;
    background: var(--_bg);
    box-shadow: var(--_shadow);
    color: inherit;
    text-align: left;
    cursor: pointer;
  }
  .item:hover {
    border-color: var(--_line);
  }
  .item[aria-current='true'] {
    border-color: var(--_accent);
  }
  .item:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .item-stage {
    padding-top: 4px;
    color: var(--_accent);
  }
  .item-main {
    display: grid;
    gap: 4px;
    min-width: 0;
  }
  .item-title .glue {
    white-space: nowrap;
  }
  .item-title .key {
    font-size: 0.75em;
    font-weight: 400;
    color: var(--_muted);
    font-family: var(--_mono);
  }
  .item-title {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
    /* Never inside a word ("Adventur / er"): lines break between words only. */
    overflow-wrap: normal;
    hyphens: manual;
  }
  .item-summary {
    font-size: var(--_sm);
    overflow-wrap: normal;
    hyphens: manual;
  }
  /* Each row measures itself: a narrow one puts its status under the title instead of squeezing it. */
  ul > li {
    container-type: inline-size;
  }
  .item-meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 12px;
    align-items: center;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .spark {
    color: var(--_ai);
  }
  .item-side {
    display: grid;
    justify-items: end;
    gap: 4px;
  }
  .empty,
  .pick {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .pick {
    border: 1px dashed var(--_line);
    border-radius: var(--_radius);
  }
  .more {
    padding: 4px 0;
  }
  .alert {
    margin: 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_danger);
    color: var(--_danger);
    font-weight: 600;
  }
  @container (max-width: 520px) {
    .item {
      grid-template-columns: 22px minmax(0, 1fr);
      padding: 16px;
    }
    .item-side {
      grid-column: 2;
      display: flex;
      justify-items: start;
      gap: 8px;
      align-items: center;
    }
  }
`,Hi=o`
  .run {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    padding: 22px 26px 12px;
  }
  .head .eyebrow {
    margin: 0;
  }
  .title {
    margin: 8px 0 4px;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 0;
    margin: 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .meta span + span::before {
    content: ' · ';
    white-space: pre;
  }
  .tl {
    list-style: none;
    margin: 0;
    padding: 4px 26px 26px;
  }
  .step {
    display: grid;
    grid-template-columns: 28px minmax(0, 1fr);
    gap: 12px;
    padding: 12px 0;
    position: relative;
  }
  .step:not(:last-child)::after {
    content: '';
    position: absolute;
    left: 13px;
    top: 40px;
    bottom: -12px;
    width: 1px;
    background: var(--_line);
  }
  .dot {
    width: 28px;
    height: 28px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .dot.person {
    background: var(--_soft);
    color: var(--_ink);
  }
  .dot.ai {
    background: var(--_voice-bg);
    color: var(--_ai);
  }
  .dot.ring {
    width: 20px;
    height: 20px;
    margin: 4px;
    border: 1px solid var(--_line);
    background: var(--_bg);
  }
  .dot.no {
    background: color-mix(in srgb, var(--_danger) 14%, transparent);
    color: var(--_danger);
  }
  .dot.stage-dot {
    background: none;
  }
  .body {
    min-width: 0;
  }
  .who {
    display: flex;
    flex-wrap: wrap;
    align-items: baseline;
    gap: 4px 8px;
    margin: 4px 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .who b {
    color: var(--_ink);
    font-weight: 600;
  }
  .who .time,
  .rule .time {
    margin-left: auto;
  }
  .human {
    margin: 0;
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  .voice {
    margin: 0;
    font-weight: 400;
    font-size: var(--_voice-size);
    line-height: 1.6;
    font-family: var(--_voice);
    white-space: pre-wrap;
    overflow-wrap: anywhere;
  }
  .step[data-first='no'] {
    padding-top: 0;
  }
  .step[data-first='no'] .dot {
    visibility: hidden;
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .rule {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 8px;
    margin: 4px 0;
    font-weight: 600;
    color: var(--_danger);
  }
  .rule .time {
    font-weight: 400;
  }
  .change-line {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 12px;
    align-items: center;
  }
  .change-title {
    font-weight: 600;
    text-decoration: none;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 8px 26px;
    color: var(--_danger);
    font-weight: 600;
  }
  .more {
    padding: 0 26px 26px;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .tl {
      padding: 4px 16px 16px;
    }
    .voice {
      font-size: var(--_voice-phone);
    }
    .who .time,
    .rule .time {
      margin-left: 0;
      flex-basis: 100%;
    }
    .alert {
      margin: 8px 16px;
    }
    .more {
      padding: 0 16px 16px;
    }
  }
`,Ui=[Vi,o`
    /* Keep the shared row breakpoint relative to the list even beside an open run. */
    .list {
      container-type: inline-size;
    }
  `],Wi=50,Gi=class extends U{static styles=[G,X,Hi];static properties={runId:{attribute:`run-id`,reflect:!0},run:{state:!0},steps:{state:!0},next:{state:!0},loading:{state:!0},loadingMore:{state:!0},error:{state:!0},gone:{state:!0},proposals:{state:!0}};offLists=null;unwatch=/* @__PURE__ */ new Map;generation=0;constructor(){super(),this.runId=null,this.run=null,this.steps=[],this.next=null,this.loading=!0,this.loadingMore=!1,this.error=null,this.gone=!1,this.proposals=/* @__PURE__ */ new Map}connectedCallback(){super.connectedCallback(),this.offLists=this.api.onListsChanged(()=>{this.next||this.load(!1)})}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null,this.stopWatching()}willUpdate(e){e.has(`runId`)&&(this.stopWatching(),this.load(!0))}async load(e=!0){let t=++this.generation;if(e&&(this.run=null,this.steps=[],this.next=null,this.loading=!0,this.gone=!1),!this.runId)this.loading=!1;else try{let e=await this.api.getAgentRun(this.runId,{limit:Wi});if(t!==this.generation)return;this.run=e.run,this.steps=e.steps,this.next=e.next,this.error=null,this.follow()}catch(e){if(t!==this.generation)return;e instanceof R&&e.status===404?this.gone=!0:this.error=this.readErrorText(e)}finally{t===this.generation&&(this.loading=!1)}}async more(){if(!this.next||!this.runId||this.loadingMore)return;this.loadingMore=!0;let e=this.generation;try{let t=await this.api.getAgentRun(this.runId,{cursor:this.next,limit:Wi});if(e!==this.generation)return;let n=new Set(this.steps.map(e=>e.index));this.steps=[...this.steps,...t.steps.filter(e=>!n.has(e.index))],this.next=t.next,this.follow()}catch(e){this.error=this.readErrorText(e)}finally{this.loadingMore=!1}}follow(){let e=new Set(this.steps.map(e=>e.changeSetId).filter(e=>!!e));for(let t of e){if(this.unwatch.has(t))continue;let e=e=>this.proposals=new Map([...this.proposals,[t,e]]),n=this.api.changes.get(t);e(n??`loading`),this.unwatch.set(t,this.api.watch(t,t=>e(t??`hidden`))),n||this.api.getChangeSet(t).catch(()=>e(`hidden`))}}stopWatching(){for(let e of this.unwatch.values())e();this.unwatch.clear(),this.proposals=/* @__PURE__ */ new Map}render(){let e=this.t.bind(this),t=this.words,n=this.run;if(!this.runId)return b`<div class="run" part="run"><p class="empty">${e(`runs.pick`)}</p></div>`;if(this.gone)return b`<div class="run" part="run"><p class="empty" role="status">${e(`run.gone`)}</p></div>`;if(!n)return b`<div class="run" part="run" aria-busy=${this.loading?`true`:`false`}>
        ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:b`<p class="empty">${e(`loading`)}</p>`}
      </div>`;let r={w:t,run:n,proposal:e=>this.proposals.get(e)??`loading`,open:e=>this.openChange({changeId:e})};return b`<article class="run" part="run" aria-labelledby="h">
      <header class="head">
        <p class="eyebrow">${e(n.kind===`trigger`?`runs.kind.trigger`:`runs.kind.chat`)}</p>
        <div id="h" class="title" part="title" role="heading" aria-level=${this.level}>${xi(t,n)}</div>
        <p class="meta">
          <span>${e(`run.started`,{when:Q(n.startedAt)})}</span>
          <span>${e(n.steps===1?`runs.steps.one`:`runs.steps.many`,{n:n.steps})}</span>
        </p>
      </header>
      ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:C}
      ${this.steps.length===0?Cr(`run`,e(`run.empty`),e(`run.empty.line`)):b`<ol class="steps tl">${_i(this.steps).map(e=>bi(r,e))}</ol>`}
      ${this.next?b`<div class="more">
            <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${()=>void this.more()}>
              ${this.loadingMore?e(`run.more.busy`):e(`run.more`)}
            </button>
          </div>`:C}
    </article>`}};W(`vetoable-agent-run`,Gi);var Ki=class{host;deps;change=null;gone=!1;loadError=null;watching=null;readVersion=null;unwatch=null;constructor(e,t){this.host=e,this.deps=t,e.addController(this)}get id(){return this.watching}follow(e){e!==this.watching&&(this.stop(),this.change=null,this.gone=!1,this.loadError=null,this.readVersion=null,this.watching=e,e&&(this.change=this.deps.api().changes.get(e)??null,this.unwatch=this.deps.api().watch(e,e=>{this.gone=e===null,this.change=e,e&&e.detail===`list`&&e.version!==this.readVersion&&this.reload(),this.host.requestUpdate()}),this.reload()),this.host.requestUpdate())}async reload(){let e=this.watching;if(e){this.loadError=null,this.readVersion=this.change?.version??null,this.host.requestUpdate();try{let t=await this.deps.api().getChangeSet(e);e===this.watching&&(this.readVersion=t.version)}catch(t){if(e!==this.watching)return;t instanceof R&&t.status===404?this.gone=!0:this.loadError=this.deps.errorText(t).text,this.host.requestUpdate()}}}markGone(){this.gone=!0,this.host.requestUpdate()}hostConnected(){if(this.watching&&!this.unwatch){let e=this.watching;this.watching=null,this.follow(e)}}hostDisconnected(){this.stop()}stop(){this.unwatch?.(),this.unwatch=null}},qi=o`
  .questions {
    margin: 0;
    padding: 4px 26px 22px;
    border-top: 1px solid var(--_line);
  }
  .q-toggle {
    all: unset;
    box-sizing: border-box;
    display: inline-flex;
    align-items: center;
    gap: 6px;
    min-height: var(--_tap);
    cursor: pointer;
    font-family: var(--vt-font, inherit);
    font-size: var(--_sm);
    font-weight: 600;
    color: var(--_muted);
  }
  .q-toggle:hover {
    color: var(--_ink);
  }
  .q-toggle:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
    border-radius: 4px;
  }
  .q-body {
    display: grid;
    gap: 16px;
  }
  .q-thread {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    gap: 22px;
  }
  .q-turn {
    display: grid;
    gap: 4px;
    min-width: 0;
    /* Brought to the top after its answer: clear of a dialog's sticky Close bar (or a host's fixed header). */
    scroll-margin-top: 64px;
  }
  .q-meta {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
  }
  .q-text {
    margin: 0;
    font-size: var(--_md);
    overflow-wrap: anywhere;
    white-space: pre-wrap;
  }
  .q-turn[data-state='sending'] {
    opacity: 0.75;
  }
  .q-state {
    margin: 4px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  /* Hidden for you: the answer used data this person may not read (amber, like every "hidden"). */
  .q-state[data-state='hidden-for-you'] {
    padding: 12px 16px;
    border-radius: var(--_radius);
    background: var(--_warn-bg);
    color: var(--_warn-ink);
  }
  .working {
    margin: 4px 0 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    font-style: italic;
    line-height: 1.6;
    color: var(--_muted);
  }
  /* The assistant's explanation: a plate, never a button; Approve and Reject are only in the decision row above. */
  .answer {
    display: grid;
    grid-template-columns: 28px minmax(0, 1fr);
    gap: 12px;
    margin-top: 8px;
    padding: 16px;
    border-radius: var(--_radius);
    background: var(--_soft);
  }
  .answer .mark {
    width: 28px;
    height: 28px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    background: var(--_voice-bg);
    color: var(--_ai);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .answer .body {
    display: grid;
    gap: 8px;
    min-width: 0;
  }
  .answer .eyebrow {
    margin: 0;
  }
  .answer .said {
    margin: 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    line-height: 1.6;
    overflow-wrap: anywhere;
    white-space: pre-wrap;
  }
  .facts {
    list-style: none;
    margin: 0;
    padding: 0;
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .fact {
    display: inline-block;
    max-width: 100%;
    padding: 2px 8px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    background: var(--_bg);
    font-family: var(--_mono);
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_ink);
    overflow-wrap: anywhere;
  }
  /* "+2 more": plain text beside the chips, not a chip. */
  .facts-more {
    align-self: center;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .basis {
    margin: 0;
    font-size: var(--_xs);
    line-height: 1.4;
    color: var(--_muted);
  }
  .q-box {
    display: grid;
    gap: 8px;
  }
  .q-field {
    position: relative;
  }
  .q-field textarea {
    display: block;
    width: 100%;
    min-height: 66px;
    padding: 12px 56px 12px 16px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    background: var(--_bg);
    color: var(--_ink);
    resize: vertical;
  }
  .q-field textarea:focus-visible {
    border-color: var(--_accent);
    outline: 3px solid color-mix(in srgb, var(--_accent) 18%, transparent);
    outline-offset: 0;
  }
  .q-send {
    position: absolute;
    right: 8px;
    bottom: 8px;
    width: 32px;
    height: 32px;
    padding: 0;
    display: grid;
    place-items: center;
    border: 0;
    border-radius: 50%;
    background: var(--_accent);
    color: var(--_on-accent);
    font-size: var(--_md);
    line-height: 1;
    cursor: pointer;
  }
  .q-send:disabled {
    opacity: 0.6;
    cursor: progress;
  }
  .q-send:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  /* A calm refusal (decided, the limit, the assistant away): words, not an alarm. */
  .q-error {
    margin: 0;
    font-size: var(--_sm);
    color: var(--_ink);
  }
  @container (max-width: 520px) {
    .questions {
      padding: 4px 16px 16px;
    }
    .answer {
      padding: 12px;
      gap: 8px;
      grid-template-columns: 24px minmax(0, 1fr);
    }
    .answer .mark {
      width: 24px;
      height: 24px;
    }
    .answer .said,
    .working {
      font-size: var(--_voice-phone);
    }
    .q-send {
      width: 44px;
      height: 44px;
      right: 4px;
      bottom: 4px;
    }
  }
`,Ji=1e3,Yi=4e3,Xi=()=>typeof crypto<`u`&&`randomUUID`in crypto?crypto.randomUUID():`q-${Date.now()}-${Math.random().toString(36).slice(2)}`,Zi=class{host;deps;open=!1;turns=[];loading=!1;loadError=null;outgoing=null;sending=!1;draft=``;watching=null;loadedFor=null;off=null;timer=null;clock=null;constructor(e,t){this.host=e,this.deps=t,e.addController(this)}follow(e){e!==this.watching&&(this.stop(),this.watching=e,this.loadedFor=null,this.turns=[],this.open=!1,this.outgoing=null,this.draft=``,this.loadError=null,e&&(this.off=this.deps.api().onQuestion(e=>e===this.watching&&this.open&&void this.load())),this.host.requestUpdate())}hostConnected(){if(this.watching&&!this.off){let e=this.watching;this.watching=null,this.follow(e)}}hostDisconnected(){this.stop()}stop(){this.off?.(),this.off=null,this.timer&&clearTimeout(this.timer),this.timer=null,this.stopClock()}stopClock(){this.clock&&clearInterval(this.clock),this.clock=null}toggle(){this.open=!this.open,this.stopClock(),this.open&&(this.clock=setInterval(()=>this.host.requestUpdate(),6e4)),this.open&&this.loadedFor!==this.watching&&this.load(),this.host.requestUpdate()}async load(){let e=this.watching;if(e){this.loading=this.turns.length===0,this.host.requestUpdate();try{let t=[],n=null;for(let r=0;r<10;r++){let r=await this.deps.api().listQuestions(e,{cursor:n,limit:100});if(t.push(...r.items),n=r.next,!n)break}if(e!==this.watching)return;this.turns=t,this.loadedFor=e,this.loadError=null}catch(t){if(e!==this.watching)return;this.loadError=t instanceof R&&t.status===404?this.deps.t(`questions.error.load`):this.deps.errorText(t).text}finally{e===this.watching&&(this.loading=!1,this.host.requestUpdate(),this.watchAnswering())}}}watchAnswering(){this.timer&&clearTimeout(this.timer),this.timer=null,this.open&&this.turns.some(e=>e.answerState===`answering`)&&(this.timer=setTimeout(()=>void this.load(),Yi))}submit(e){if(e instanceof KeyboardEvent&&(e.key!==`Enter`||e.shiftKey||e.isComposing))return;e.preventDefault();let t=this.draft.trim();if(!t||this.sending)return;if(t.length>Ji){this.outgoing={id:Xi(),text:t,error:this.deps.t(`questions.error.too-long`)},this.host.requestUpdate();return}let n=this.outgoing?.error&&this.outgoing.text===t;this.deliver(e,n?{...this.outgoing,error:null}:{id:Xi(),text:t,error:null})}deliver(e,t){let n=this.watching;if(!n)return;this.outgoing=t,this.sending=!0,this.host.requestUpdate();let r;try{r=On(e,()=>this.deps.api().askQuestion(n,t.id,t.text))}catch(e){r=Promise.reject(e)}r.then(e=>{n===this.watching&&(this.turns=[...this.turns.filter(t=>t.id!==e.id),e].sort((e,t)=>e.seq-t.seq),this.loadedFor=n,this.outgoing=null,this.draft=``,this.deps.reloadChange(),this.host.updateComplete.then(()=>this.reveal(e.id)))},e=>{n===this.watching&&(this.outgoing={...t,error:this.failedText(e)},e instanceof R&&(e.status===409||e.status===429)&&this.deps.reloadChange())}).finally(()=>{this.sending=!1,this.host.requestUpdate(),this.watchAnswering(),this.host.updateComplete.then(()=>this.focusBox())})}box(e,t){let{t:n}=e,r=this.outgoing;return b`<form class="q-box" part="question-form" @submit=${e=>e.preventDefault()}>
      <label class="vh" for="q-input">${n(`questions.input`)}</label>
      <div class="q-field">
        <textarea
          id="q-input"
          rows="2"
          maxlength=${1200}
          data-action="askQuestion"
          placeholder=${n(`questions.placeholder`)}
          .value=${this.draft}
          ?disabled=${t||this.sending}
          @input=${e=>this.draft=e.target.value}
          @keydown=${e=>this.submit(e)}
        ></textarea>
        <button type="button" class="q-send" part="question-send" data-action="askQuestion" aria-label=${n(`questions.send`)} ?disabled=${t||this.sending} @click=${e=>this.submit(e)}>
          <span aria-hidden="true">↑</span>
        </button>
      </div>
      ${r?.error?b`<p class="q-error" role="alert" part="question-error">${r.error}</p>`:C}
    </form>`}reveal(e){this.host.renderRoot?.querySelector(`.q-turn[data-id="${CSS.escape(e)}"]`)?.scrollIntoView({block:`start`})}focusBox(){this.host.renderRoot?.querySelector(`#q-input`)?.focus({preventScroll:!0})}failedText(e){if(e instanceof R){let t=e.status===409?`decided`:e.status===429?`limit`:e.status===503?`unavailable`:null;if(t)return this.deps.t(`questions.error.${t}`)}return this.deps.errorText(e).text}};function Qi(e){return!!e&&e.features.ask===!0&&!!e.me&&e.me.staff}function $i(e,t,n=Date.now()){let r=new Date(t).getTime();if(Number.isNaN(r))return``;let i=Math.max(0,Math.round((n-r)/1e3));return i<60?e(`questions.when.now`):i<3600?e(`questions.when.min`,{n:Math.floor(i/60)}):i<86400?e(`questions.when.hour`,{n:Math.floor(i/3600)}):e(`questions.when.day`,{n:Math.floor(i/86400)})}function ea(e){return e.fieldLabel||(e.field?q(e.field).replace(/ (\S)/g,(e,t)=>` ${t.toLowerCase()}`):``)}function ta(e){let t=e.key?`#${e.key}`:null,n=e.recordName?[e.recordName,t].filter(Boolean).join(` · `):[e.entity?q(e.entity,e.entityLabel):null,t].filter(Boolean).join(` `),r=e.field?` · ${ea(e)}${e.value===null?``:` ${e.value}`}`:e.value===null?``:` ${e.value}`;return`${n||e.tool}${r}`.trim()}var na=3,ra=3;function ia(e){let t=/* @__PURE__ */ new Map;for(let n of e){if(n.field&&n.key!==null&&n.value===n.key||n.field&&n.recordName&&n.value===n.recordName)continue;let e=`${n.entity??``}\u0000${n.key??``}`,r=t.get(e);r?r.push(n):t.set(e,[n])}let n=[],r=0;for(let e of t.values()){if(n.length>=na){r+=e.length;continue}let t=ta({...e[0],field:null,value:null}),i=e.filter(e=>e.field||e.value!==null),a=i.slice(0,ra).map(e=>e.field?`${ea(e)}${e.value===null?``:` ${e.value}`}`:e.value);r+=i.length-a.length,n.push([t,...a].join(` · `))}return{chips:n,more:r}}function aa(e){return e.charAt(0).toUpperCase()+e.slice(1)}function oa(e,t){let{t:n}=e,r=t.answer;return b`<div class="answer" part="question-answer">
    <span class="mark" aria-hidden="true">✦</span>
    <div class="body">
      <p class="eyebrow">${n(`questions.answer.label`)}</p>
      <p class="said">${r.text}</p>
      ${(()=>{let{chips:e,more:t}=ia(r.facts);return e.length>0?b`<ul class="facts" aria-label=${n(`questions.facts`)}>
              ${e.map(e=>b`<li><code class="fact">${e}</code></li>`)}
              ${t>0?b`<li class="facts-more" part="facts-more">${n(`questions.facts.more`,{n:t})}</li>`:C}
            </ul>`:C})()}
      <p class="basis">${n(`questions.answer.basis`)}</p>
    </div>
  </div>`}function sa(e,t){let n=t.records[0];return n?e.t(`chat.working.entity`,{entity:q(n.entity,n.entityLabel).toLowerCase()}):e.t(`questions.working`)}function ca(e,t,n){let{t:r}=e;switch(n.answerState){case`answering`:return b`<p class="working" part="question-working" role="status">${sa(e,t)}</p>`;case`failed`:return b`<p class="q-state" data-state="failed">${r(`questions.failed`)}</p>`;case`interrupted`:return b`<p class="q-state" data-state="interrupted">${r(`questions.interrupted`)}</p>`;case`hidden-for-you`:return b`<p class="q-state" data-state="hidden-for-you" part="question-hidden">${r(`questions.hidden`,{who:n.askedByName})}</p>`;default:return n.answer?oa(e,n):C}}function la(e,t,n){let{t:r}=e,i=n.statusAtAsk===t.status?null:aa(jr(r,n.statusAtAsk));return b`<li class="q-turn" part="question" data-id=${n.id} data-state=${n.answerState}>
    <p class="q-meta">${r(`questions.asked`,{who:n.askedByName})} · <time datetime=${n.askedAt} title=${n.askedAt}>${$i(r,n.askedAt)}</time></p>
    <p class="q-text">${n.text}</p>
    ${i?b`<p class="q-meta">${r(`questions.at-status`,{status:i})}</p>`:C}
    ${ca(e,t,n)}
  </li>`}function ua(e,t,n,r){let{t:i}=e;if(!r.meta||!t.canAsk&&t.questionCount===0&&n.turns.length===0)return C;let a=t.questionCount>0?i(`questions.count`,{n:t.questionCount}):i(`questions.ask`),o=t.status!==`waiting`&&t.status!==`proposed`,s=n.outgoing;return b`<section class="questions" part="questions" aria-label=${i(`questions.label`)}>
    <button type="button" class="q-toggle" part="questions-toggle" aria-expanded=${n.open?`true`:`false`} aria-controls=${n.open?`q-body`:C} @click=${()=>n.toggle()}>
      ${a} <span aria-hidden="true">${n.open?`▾`:`▸`}</span>
    </button>
    ${n.open?b`<div id="q-body" class="q-body">
          ${n.loading?b`<p class="q-meta" role="status">${i(`questions.loading`)}</p>`:C}
          ${n.loadError?b`<p class="q-error" role="alert">${n.loadError}</p>`:C}
          <ol class="q-thread" aria-live="polite">
            ${n.turns.map(n=>la(e,t,n))}
            ${s&&!s.error?b`<li class="q-turn" data-state="sending">
                  <p class="q-meta">${i(`questions.sending`)}</p>
                  <p class="q-text">${s.text}</p>
                  <p class="working" part="question-working" role="status">${sa(e,t)}</p>
                </li>`:C}
          </ol>
          ${t.canAsk&&!r.readOnly?n.box(e,r.offline):b`<p class="q-meta" part="questions-closed">${i(o?`questions.closed`:`questions.limit-reached`)}</p>`}
        </div>`:C}
  </section>`}function da(e,t,n){return!n||!t.canAsk?C:b`<button type="button" class="btn quiet" part="ask-link" @click=${()=>e.openChange(t.id)}>${e.t(`questions.link`)} ↗</button>`}var fa=class e extends U{static styles=[G,X,Mi,ji,qi];static properties={changeId:{attribute:`change-id`,reflect:!0},compact:{type:Boolean,reflect:!0},statusSentence:{attribute:`status-sentence`,type:Boolean},runOpen:{state:!0},moreOpen:{state:!0},busy:{state:!0},rejecting:{state:!0},withdrawing:{state:!0},notice:{state:!0},announce:{state:!0},armed:{state:!0},meta:{state:!0},extReady:{state:!0}};disarmTimer=null;data=new Ki(this,{api:()=>this.api,errorText:e=>({text:this.readErrorText(e)})});thread=new Zi(this,{api:()=>this.api,errorText:e=>this.errorText(e),reloadChange:()=>void this.data.reload(),t:(e,t)=>this.t(e,t)});lastStatus=null;reasonText=``;constructor(){super(),this.changeId=null,this.compact=!1,this.statusSentence=!1,this.runOpen=!1,this.moreOpen=!1,this.busy=null,this.rejecting=!1,this.withdrawing=!1,this.notice=null,this.announce=``,this.armed=null,this.meta=null,this.extReady={}}connectedCallback(){super.connectedCallback(),this.api.meta().then(e=>this.meta=e,()=>this.meta=null)}get change(){return this.data.change}get gone(){return this.data.gone}get loadError(){return this.data.loadError}updated(e){e.has(`moreOpen`)&&this.moreOpen&&this.renderRoot.querySelector(`[part=compact-body]`)?.scrollIntoView({block:`nearest`,behavior:`smooth`})}willUpdate(e){if(e.has(`changeId`)&&this.changeId!==this.data.id&&(this.notice=null,this.rejecting=!1,this.withdrawing=!1,this.lastStatus=null,this.disarm(),this.data.follow(this.changeId),this.thread.follow(this.changeId)),this.armed&&this.change?.version!==this.armed.version&&this.disarm(),this.change){let e=Z(this.change);this.lastStatus!==null&&this.lastStatus!==e&&(this.announce=this.t(`announce.status`,{status:jr(this.t.bind(this),e)})),this.lastStatus=e}}reload(){return this.data.reload()}act(e,t,n,r){let i=this.change;if(!i||this.busy)return;this.busy=t,this.notice=null;let a;try{a=On(e,()=>{switch(t){case`approve`:return this.api.approve(i.id,i.version);case`reject`:return this.api.reject(i.id,i.version,n??null);case`withdraw`:return this.api.withdraw(i.id,i.version);case`apply`:return this.api.apply(i.id,i.version);case`revert`:return this.api.revert(i.id,i.version)}},r)}catch(e){a=Promise.reject(e)}a.then(e=>{this.rejecting=!1,this.withdrawing=!1;let n={changeId:i.id,action:t,status:e.id===i.id?e.status:this.change?.status??i.status,version:e.version};e.id!==i.id&&(n.newChangeId=e.id),this.emit(`vetoable-decided`,n)},e=>{if(e instanceof R&&e.movedOn)this.notice={kind:`moved`,text:this.t(`error.version-mismatch`)};else if(e instanceof R&&e.status===404)this.data.markGone();else{let{code:t,text:n}=this.errorText(e);this.notice={kind:t===`conflict`||t===`forbidden`?`moved`:`error`,text:n}}e instanceof R&&e.movedOn&&this.emit(`vetoable-error`,{code:`version-mismatch`,status:412,traceId:e.traceId})}).finally(()=>{this.busy=null,this.updateComplete.then(()=>this.renderRoot.querySelector(`.card`)?.focus({preventScroll:!0}))})}onKey(t){if(t.repeat)return;let n=t.key.toLowerCase();if(n!==`a`&&this.disarm(),t.ctrlKey||t.altKey||t.metaKey)return this.disarm();let r=t.composedPath()[0];if(r instanceof HTMLInputElement||r instanceof HTMLTextAreaElement||r instanceof HTMLElement&&r.isContentEditable)return this.disarm();let i=this.change;if(!i||n!==`a`&&n!==`r`)return;let a=this.renderRoot.querySelector(`[part~=actions] button[data-key="${n}"]`);if(a&&!a.disabled){if(t.preventDefault(),n===`r`)return this.openReject();if(!this.armed||this.armed.version!==i.version){if(!t.isTrusted)return;this.armed={version:i.version},this.announce=this.t(`action.approve.armed`,{what:this.armedWhat(i)}),this.disarmTimer=setTimeout(()=>this.disarm(),e.ARM_MS)}else this.disarm(),this.act(t,`approve`,void 0,a)}}static ARM_MS=2e3;armedWhat(e){return sr(this.words,e)??J(this.words,e,V)}disarm(){this.disarmTimer&&clearTimeout(this.disarmTimer),this.disarmTimer=null,this.armed&&(this.armed=null,this.announce=``)}onFocusOut(e){let t=e.relatedTarget,n=e.currentTarget;t&&(n.contains(t)||this.renderRoot.contains(t))||this.disarm()}disconnectedCallback(){super.disconnectedCallback(),this.disarm()}openWithdraw(){this.withdrawing=!0,this.updateComplete.then(()=>this.renderRoot.querySelector(`.withdraw-form [data-action=withdraw]`)?.focus())}openReject(){this.rejecting=!0,this.reasonText=``,this.updateComplete.then(()=>this.renderRoot.querySelector(`#reason`)?.focus())}rejectNow(e){if(e instanceof KeyboardEvent&&e.key!==`Enter`)return;e.preventDefault();let t=this.reasonText.trim();this.act(e,`reject`,t===``?null:t)}button(e,t,n,r,i,a){let o=this.busy===e;return b`<button
      data-key=${a??C}
      type="button"
      class=${e===`reject`?r?`btn danger lead`:`btn danger`:r?`btn primary`:`btn`}
      part=${r?`button button-primary`:`button`}
      data-action=${e}
      ?disabled=${this.busy!==null||this.connection===`offline`}
      aria-busy=${o?`true`:`false`}
      @click=${t=>this.act(t,e,i)}
    >
      ${o?this.t(n):e===`approve`&&this.armed&&this.change?this.t(`action.approve.armed`,{what:this.armedWhat(this.change)}):this.t(t)}
      ${a&&!o?b`<kbd aria-hidden="true">${a.toUpperCase()}</kbd>`:C}
    </button>`}actions(e){let t=e.status===`waiting`,n=[];e.can.approve&&t&&!this.rejecting&&(e.outOfDate?(n.push(this.button(`reject`,`action.reject.out-of-date`,`action.reject.busy`,!0,this.t(`action.reject.out-of-date.reason`))),n.push(this.button(`approve`,`action.approve.anyway`,`action.approve.busy`,!1,void 0,`a`))):(n.push(this.button(`approve`,`action.approve`,`action.approve.busy`,!0,void 0,`a`)),n.push(b`<button type="button" class="btn danger" part="button" data-key="r" ?disabled=${this.busy!==null} @click=${()=>this.openReject()}>
          ${this.t(`action.reject.open`)} <kbd aria-hidden="true">R</kbd>
        </button>`))),e.can.apply&&n.push(this.button(`apply`,`action.apply`,`action.apply.busy`,n.length===0)),e.can.withdraw&&!this.withdrawing&&n.push(b`<button type="button" class=${this.compact?`btn quiet`:`btn`} part="button" ?disabled=${this.busy!==null} @click=${()=>this.openWithdraw()}>
        ${this.t(`action.withdraw.open`)}
      </button>`),e.canTakeBack&&n.push(this.button(`revert`,`action.revert`,`action.revert.busy`,!1));let r=this.rejecting&&e.can.approve&&t?b`<form class="reject-form" @submit=${e=>e.preventDefault()}>
            <label for="reason">${this.t(`action.reject.reason`)}</label>
            <input id="reason" name="reason" maxlength="500" autocomplete="off" data-action="reject" @keydown=${e=>this.rejectNow(e)} @input=${e=>this.reasonText=e.target.value} />
            <div class="actions">
              <button type="button" class="btn danger" part="button button-danger" data-action="reject" ?disabled=${this.busy!==null||this.connection===`offline`} @click=${e=>this.rejectNow(e)}>
                ${this.busy===`reject`?this.t(`action.reject.busy`):this.t(`action.reject`)}
              </button>
              <button type="button" class="btn" part="button" ?disabled=${this.busy!==null} @click=${()=>this.rejecting=!1}>${this.t(`action.cancel`)}</button>
            </div>
          </form>`:C,i=this.withdrawing&&e.can.withdraw?b`<div class="reject-form withdraw-form" role="group" aria-labelledby="withdraw-q">
            <p id="withdraw-q">${this.t(`action.withdraw.confirm`)}</p>
            <div class="actions">
              ${this.button(`withdraw`,`action.withdraw`,`action.withdraw.busy`,!0)}
              <button type="button" class="btn" part="button" ?disabled=${this.busy!==null} @click=${()=>this.withdrawing=!1}>${this.t(`action.withdraw.keep`)}</button>
            </div>
          </div>`:C,a=this.compact?b`<button type="button" class="more-toggle" part="more-toggle" aria-expanded=${this.moreOpen?`true`:`false`} @click=${()=>this.moreOpen=!this.moreOpen}>${this.t(`card.details`)} ${this.moreOpen?`▾`:`▸`}</button>`:C;return b`${r}${i}
      ${n.length>0||this.compact?b`<div class="actions" part="actions" role="group" aria-label=${this.t(`actions.label`)}>${n}<slot name="actions-extra"></slot>${this.compact?da(this.cardWords,e,Qi(this.meta)):C}${a}</div>`:b`<slot name="actions-extra"></slot>`}`}get cardWords(){return{...this.words,server:e=>this.server(e),level:this.level,subLevel:this.subLevel,openRun:e=>{(this.runOpen||this.emit(`vetoable-open-run`,{runId:e},!0))&&(this.runOpen=!this.runOpen)},runOpen:this.runOpen,openChange:e=>this.openChange({changeId:e}),extensions:this.meta?.extensions??[],extensionReady:e=>{let t=this.extReady[e.id];return t===void 0&&queueMicrotask(()=>{this.extReady[e.id]===void 0&&(this.extReady={...this.extReady,[e.id]:!1},$r({script:e.script,element:e.cardElement??e.element}).then(t=>this.extReady={...this.extReady,[e.id]:t}))}),t===!0}}}render(){let e=this.t.bind(this),t=b`<div class="vh" role="status" aria-live="polite">${this.announce}</div>`;if(!this.changeId)return b`<div class="card empty" part="card">${e(`no-change`)}</div>`;if(this.gone)return b`<div class="card" part="card" tabindex="-1"><p class="empty" role="status">${e(`error.not-found`)}</p></div>${t}`;let n=this.change;if(!n)return b`<div class="card" part="card" aria-busy=${this.loadError?`false`:`true`}>
        ${this.loadError?b`<p class="alert" role="alert">${this.loadError}</p>
              <div class="actions"><button type="button" class="btn" part="button" @click=${()=>void this.reload()}>${e(`retry`)}</button></div>`:b`<p class="empty">${e(`loading`)}</p>`}
      </div>`;let r=this.cardWords;return b`<article class="card" part="card" tabindex="-1" aria-labelledby="title" data-status=${Z(n)} @keydown=${e=>this.onKey(e)} @focusout=${e=>this.onFocusOut(e)}>
        ${oi(r,this.connection)} ${li(r,n,this.compact,this.statusSentence)}
        ${this.compact?C:hi(r,n)}
        ${this.statusSentence?C:fi(r,n)}
        ${this.notice?b`<p class="alert" role="alert" data-kind=${this.notice.kind}>${this.notice.text}</p>`:C}
        ${this.actions(n)}
        ${this.compact?this.moreOpen?b`<div class="compact-body" part="compact-body">${hi(r,n)} ${mi(r,n,!1)}</div>`:C:mi(r,n)}
        ${this.compact?C:ua(r,n,this.thread,{meta:Qi(this.meta),offline:this.connection===`offline`,readOnly:this.api.readOnly})}
      </article>
      ${t}`}};W(`vetoable-change`,fa);function pa(e,t,n,r){let{t:i}=e,a=ur(e,t),o=xr(Z(t));return b`<button type="button" class="item" part="item" aria-current=${n?`true`:`false`} @click=${r}>
    <span class="item-stage">${o?br(o,`head`):C}</span>
    <span class="item-main">
      <span class="item-title">${pr(e,t)}${t.isTrial?b` <span class="pill trial" part="trial">${i(`badge.trial`)}</span>`:C}</span>
      ${a?fr(a,`item-summary`,`item-summary`):C}
      <span class="item-meta">
        <span>${t.author.person}${t.author.via?b` ${i(`list.via`)} <span class="spark" role="img" aria-label=${i(`ai.badge.label`)}>✦</span> ${t.author.via}`:C}</span>
        ${t.requiredApprovals>1?b`<span>${i(`list.approvals`,{given:t.approvals,required:t.requiredApprovals})}</span>`:C}
      </span>
    </span>
    <span class="item-side">${Nr(i,t)} ${Y(t.createdAt,!0)}</span>
  </button>`}var ma=[`all`,`waiting-for-me`,`mine`],ha=100,ga=[`Pending`,`Approved`,`Applied`,`Rejected`,`Withdrawn`,`Expired`,`Stale`,`Failed`,`Reverted`],_a=class extends U{static styles=[G,X,Vi];static properties={view:{reflect:!0},status:{},limit:{type:Number},detail:{reflect:!0},selected:{reflect:!0},opened:{state:!0},items:{state:!0},next:{state:!0},loading:{state:!0},loadingMore:{state:!0},error:{state:!0}};offLists=null;generation=0;constructor(){super(),this.view=`all`,this.status=null,this.mineWaiting=0,this.limit=20,this.detail=`none`,this.selected=null,this.opened=!1,this.items=[],this.next=null,this.loading=!0,this.loadingMore=!1,this.error=null}connectedCallback(){super.connectedCallback(),this.offLists=this.api.onListsChanged(()=>void this.refresh())}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null}willUpdate(e){(e.has(`view`)||e.has(`status`)||e.has(`limit`))&&this.refresh(!0)}get safeView(){return ma.includes(this.view)?this.view:`all`}get pageSize(){let e=Math.floor(Number(this.limit));return e>=1?Math.min(e,ha):20}async refresh(e=!1){let t=++this.generation;e&&(this.loading=!0,this.items=[],this.next=null),this.error=null;try{let n=this.statuses,r=Math.min(ha,Math.max(this.pageSize,e?0:this.items.length)),i=await this.api.listChangeSets({view:this.safeView,status:n,limit:r});if(t!==this.generation)return;if(this.items=i.items,this.next=i.next,this.autoSelect(),this.safeView===`waiting-for-me`&&i.items.length===0){let e=await this.api.listChangeSets({view:`mine`,status:[`Pending`],limit:20}).catch(()=>null);t===this.generation&&(this.mineWaiting=e?.items.length??0)}else this.mineWaiting=0}catch(e){t===this.generation&&(this.error=this.readErrorText(e))}finally{t===this.generation&&(this.loading=!1)}}async more(){if(!this.next||this.loadingMore)return;this.loadingMore=!0;let e=this.generation;try{let t=await this.api.listChangeSets({view:this.safeView,status:this.statuses,limit:this.pageSize,cursor:this.next});if(e!==this.generation)return;let n=new Set(this.items.map(e=>e.id));this.items=[...this.items,...t.items.filter(e=>!n.has(e.id))],this.next=t.next}catch(e){this.error=this.readErrorText(e)}finally{this.loadingMore=!1}}autoSelect(){this.detail===`inline`&&!this.selected&&this.items[0]&&(this.selected=this.items[0].id)}move(e){if(e.ctrlKey||e.altKey||e.metaKey)return;let t=e.key.toLowerCase();if(t!==`j`&&t!==`k`)return;let n=[...this.renderRoot.querySelectorAll(`ul .item`)],r=n.indexOf(e.composedPath()[0]);r<0||(e.preventDefault(),n[Math.max(0,Math.min(n.length-1,r+(t===`j`?1:-1)))].focus())}choose(e){this.emit(`vetoable-open`,{changeId:e},!0)&&this.detail===`inline`&&(this.selected=e,this.opened=!0,this.updateComplete.then(()=>{let e=this.renderRoot.querySelector(`.back`);e&&getComputedStyle(e).display!==`none`&&e.focus()}))}back(){this.opened=!1,this.updateComplete.then(()=>{let e=[...this.renderRoot.querySelectorAll(`ul .item`)];(e.find(e=>e.getAttribute(`aria-current`)===`true`)??e[0])?.focus()})}get statuses(){let e=(this.status??``).split(`,`).map(e=>e.trim()).filter(Boolean);return e.length===0&&this.safeView===`mine`?[...ga]:e}countLine(){let e=this.items.length,t=this.safeView===`waiting-for-me`?e===1?`list.count.waiting-for-me.one`:`list.count.waiting-for-me.many`:e===1?`list.count.one`:`list.count.many`,n=this.t(t,{n:e});return this.next?this.t(`list.count.more`,{count:n}):n}renderList(){let e=this.t.bind(this),t=this.safeView;return b`<section class="list" part="list" aria-labelledby="list-title" aria-busy=${this.loading?`true`:`false`}>
      <header class="list-head">
        <div id="list-title" class="list-title" role="heading" aria-level=${this.level}>${e(`list.title.${t}`)}</div>
        ${this.loading?C:b`<p class="count" role="status">${this.countLine()}</p>`}
      </header>
      ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:C}
      ${this.loading?b`<p class="empty loading">${e(`loading`)}</p>`:this.items.length===0&&!this.error?b`<slot name="empty"
              >${t===`waiting-for-me`&&this.mineWaiting>0?b`<div class="empty-mine" part="empty-mine">
                    ${Cr(`inbox`,e(`list.empty.waiting-for-me.asker`),e(this.mineWaiting===1?`list.empty.mine-waiting.one`:`list.empty.mine-waiting.many`,{n:this.mineWaiting}))}
                    <button type="button" class="linkish" part="to-mine" @click=${()=>this.emit(`vetoable-open-mine`,{},!0)}>${e(`list.to-mine`)} →</button>
                  </div>`:t===`waiting-for-me`?Cr(`inbox`,e(`list.empty.waiting-for-me`),e(`list.empty.waiting-for-me.line`)):b`<p class="empty">${e(t===`mine`&&this.status?`list.empty.mine.filtered`:`list.empty.${t}`)}</p>`}</slot
            >`:b`<ul aria-label=${e(`list.label`)} @keydown=${e=>this.move(e)}>
              ${this.items.map(e=>b`<li>${pa(this.words,e,this.selected===e.id,()=>this.choose(e.id))}</li>`)}
            </ul>`}
      ${this.next?b`<div class="more">
            <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${()=>void this.more()}>
              ${this.loadingMore?e(`list.more.busy`):e(`list.more`)}
            </button>
          </div>`:C}
    </section>`}render(){let e=this.detail===`inline`;return b`<div class=${e?`wrap inline`:`wrap`} data-open=${e&&this.opened?`yes`:C}>
      ${this.renderList()}
      ${e?this.selected?b`<div class="detail">
            <button type="button" class="linkish back" part="back" @click=${()=>this.back()}>← ${this.t(`list.back`)}</button>
            <vetoable-change
              exportparts="card,title,status,diff,diff-row,before,after,now,effects,actions,button,button-primary,reason,why,decisions"
              change-id=${this.selected}
              heading-level=${this.level}
              theme=${this.theme??C}
              base-url=${this.baseUrl??C}
            ></vetoable-change></div>`:this.loading||this.items.length===0?C:b`<p class="pick">${this.t(`list.pick`)}</p>`:C}
    </div>`}},va=class extends _a{constructor(){super(),this.view=`waiting-for-me`,this.detail=`inline`}};W(`vetoable-changes`,_a),W(`vetoable-inbox`,va);var ya=class extends U{static styles=[G,X,o`
      :host {
        display: inline-block;
        container-type: normal;
      }
      .badge {
        display: inline-flex;
        align-items: center;
        gap: 6px;
        min-height: 32px;
        padding: 4px 8px;
        border-radius: var(--_radius-code);
        border: 1px solid color-mix(in srgb, var(--_accent) 35%, var(--_line));
        background: var(--_bg);
        color: var(--_accent);
        font-weight: 600;
        font-size: var(--_xs);
        line-height: 1;
        cursor: pointer;
      }
      .badge[data-kind='approved'] {
        border-color: color-mix(in srgb, var(--_add) 35%, var(--_line));
        color: var(--_add);
      }
      .badge svg {
        width: 16px;
        height: 11px;
      }
      .badge:focus-visible {
        outline: 2px solid var(--_accent);
        outline-offset: 2px;
      }
    `];static properties={entity:{reflect:!0},recordKey:{attribute:`key`,reflect:!0},summary:{state:!0}};offLists=null;generation=0;constructor(){super(),this.entity=null,this.recordKey=null,this.summary=null}connectedCallback(){super.connectedCallback(),this.offLists=this.api.onListsChanged(()=>void this.refresh())}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null}willUpdate(e){(e.has(`entity`)||e.has(`recordKey`))&&this.refresh()}async refresh(){let e=++this.generation;if(!this.entity||!this.recordKey)this.summary=null;else try{let t=await this.api.recordSummary(this.entity,this.recordKey);e===this.generation&&(this.summary=t)}catch(t){if(e!==this.generation)return;this.summary=null,t instanceof R&&t.status===404||this.errorText(t)}}text(e){let t=t=>e[t],n=n=>this.t(e.capped?`badge.${n}.capped`:t(n)===1?`badge.${n}.one`:`badge.${n}.many`,{n:t(n)});return e.waiting>0?{kind:`waiting`,text:n(`waiting`)}:e.approved>0?{kind:`approved`,text:n(`approved`)}:null}updated(){this.toggleAttribute(`empty`,!(this.summary&&this.text(this.summary)))}choose(){let e=this.summary;e&&this.openChange({changeId:e.lastChangeId,entity:e.entity,key:e.key})}render(){let e=this.summary,t=e?this.text(e):null,n=`${this.entity??``} ${V(this.recordKey??``).join(` · `)}`.trim();return b`<span role="status">
      ${t?b`<button
            type="button"
            class="badge"
            part="badge"
            data-kind=${t.kind}
            aria-label=${this.t(`badge.label`,{text:t.text,record:n})}
            @click=${()=>this.choose()}
          >
            ${br(t.kind===`approved`?`apply`:`review`,`pill`)} ${t.text}
          </button>`:C}
    </span>`}};W(`vetoable-record-badge`,ya);function ba(e=/* @__PURE__ */ new Date){return`vetoable-audit-${e.toISOString().slice(0,19).replace(/[:T]/g,`-`)}.jsonl`}async function xa(e=window,t=ba()){if(typeof e.showSaveFilePicker==`function`){let n;try{n=await(await e.showSaveFilePicker({suggestedName:t,types:[{description:`JSON lines`,accept:{"application/x-ndjson":[`.jsonl`]}}]})).createWritable()}catch{return null}return{sink:{write:e=>n.write(e),close:()=>n.close(),abort:e=>n.abort(e).catch(()=>void 0)},finish:()=>void 0}}let n=vn();return{sink:n,finish:e=>{if(!e.complete||n.aborted)return;let r=URL.createObjectURL(n.blob()),i=document.createElement(`a`);i.href=r,i.download=t,i.rel=`noopener`,document.body.append(i),i.click(),i.remove(),setTimeout(()=>URL.revokeObjectURL(r),1e4)}}}var Sa=o`
  .audit {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 16px;
    align-items: center;
    justify-content: space-between;
    padding: 22px 26px 12px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .tools,
  .buttons {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .search {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(12em, 1fr));
    gap: 12px 16px;
    padding: 4px 26px 16px;
    border-bottom: 1px solid var(--_line);
  }
  .field {
    display: grid;
    gap: 4px;
    font-size: var(--_xs);
    font-weight: 600;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .field input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    font-size: var(--_md);
    text-transform: none;
    letter-spacing: normal;
    background: var(--_bg);
    color: var(--_ink);
    font: inherit;
    font-weight: 400;
    min-width: 0;
  }
  .buttons {
    grid-column: 1 / -1;
  }
  .out {
    padding: 12px 14px 22px;
  }
  .count {
    margin: 4px 12px 8px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .note,
  .outcome {
    margin: 8px 12px;
    padding: 12px 16px;
    border-radius: var(--_radius);
    border: 1px solid var(--_line);
    font-size: var(--_sm);
    font-weight: 600;
  }
  .outcome[data-kind='ok'] {
    border-color: var(--_add);
    color: var(--_add);
  }
  .outcome[data-kind='warn'] {
    border-color: var(--_warn);
    color: var(--_warn);
  }
  .outcome[data-kind='bad'] {
    border-color: var(--_danger);
    color: var(--_danger);
  }
  .alert {
    margin: 8px 12px;
    color: var(--_danger);
    font-weight: 600;
  }
  .journal .change {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    min-height: 0;
  }
  .verify {
    margin: 8px 12px 0;
  }
  .more {
    padding: 12px 12px 0;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .search {
      padding: 4px 16px 16px;
    }
    .out {
      padding: 8px 4px 16px;
    }
  }
`;function Ca(e,t=0){if(!/^\d{4}-\d{2}-\d{2}$/.test(e))return;let n=/* @__PURE__ */ new Date(`${e}T00:00:00`);return n.setDate(n.getDate()+t),n.toISOString()}var wa=class extends U{static styles=[G,X,Ai,Sa];static properties={changeSet:{attribute:`change-set`,reflect:!0},limit:{type:Number},query:{state:!0},items:{state:!0},next:{state:!0},loading:{state:!0},error:{state:!0},forbidden:{state:!0},verifying:{state:!0},verified:{state:!0},exporting:{state:!0},exported:{state:!0},staffOnly:{state:!0}};generation=0;offLists=null;constructor(){super(),this.changeSet=null,this.limit=100,this.query={},this.items=[],this.next=null,this.loading=!1,this.error=null,this.forbidden=!1,this.verifying=!1,this.verified=null,this.exporting=null,this.exported=null,this.staffOnly=!1}connectedCallback(){super.connectedCallback(),this.search(this.changeSet?{changeSet:this.changeSet}:{}),this.offLists=this.api.onListsChanged(()=>void this.follow())}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null}async follow(){if(this.loading||this.forbidden||this.staffOnly)return;let e=this.generation;try{let t=await this.api.listAudit({...this.query,limit:Math.min(500,Math.max(this.pageSize,this.items.length))});if(e!==this.generation||this.loading)return;let n=this.items.map(e=>e.seq).join(`,`);if(t.items.map(e=>e.seq).join(`,`)===n)return;this.items=t.items,this.next=t.next,this.verified=null}catch{}}get pageSize(){let e=Math.floor(Number(this.limit));return e>=1?Math.min(e,500):100}async search(e){let t=++this.generation;this.query=e,this.loading=!0,this.error=null,this.forbidden=!1,this.verified=null;try{let n=await this.api.listAudit({...e,limit:this.pageSize});if(t!==this.generation)return;this.items=n.items,this.next=n.next}catch(e){if(t!==this.generation)return;this.items=[],this.next=null,e instanceof R&&e.status===403?await this.notStaff()?this.staffOnly=!0:this.forbidden=!0:this.error=this.readErrorText(e)}finally{t===this.generation&&(this.loading=!1)}}slash(e){if(e.key!==`/`||e.ctrlKey||e.altKey||e.metaKey)return;let t=e.composedPath()[0];if(t instanceof HTMLInputElement||t instanceof HTMLTextAreaElement||t instanceof HTMLElement&&t.isContentEditable)return;let n=this.renderRoot.querySelector(`.search input`);n&&(e.preventDefault(),n.focus())}submit(e){e.preventDefault();let t=new FormData(e.currentTarget),n=e=>String(t.get(e)??``).trim()||void 0;this.search({changeSet:n(`changeSet`),record:n(`record`),actor:n(`actor`),from:Ca(n(`from`)??``),to:Ca(n(`to`)??``,1)})}async more(){if(!this.next||this.loading)return;let e=this.generation;this.loading=!0;try{let t=await this.api.listAudit({...this.query,cursor:this.next,limit:this.pageSize});if(e!==this.generation)return;let n=new Set(this.items.map(e=>e.seq));this.items=[...this.items,...t.items.filter(e=>!n.has(e.seq))],this.next=t.next}catch(e){this.error=this.readErrorText(e)}finally{this.loading=!1}}async verify(){if(!this.verifying){this.verifying=!0;try{this.verified=await this.api.verifyAudit(this.query.changeSet)}catch(e){this.verified=e instanceof R&&e.status===403?this.t(`audit.forbidden`):this.errorText(e).text}finally{this.verifying=!1}}}async export(){if(this.exporting!==null)return;let e=await xa();if(!e){this.exported={kind:`warn`,text:this.t(`audit.export.cancelled`)};return}this.exporting=0,this.exported=null;let t={write:t=>(this.exporting=(this.exporting??0)+t.byteLength,e.sink.write(t)),close:()=>e.sink.close(),abort:t=>e.sink.abort?.(t)};try{let n=await this.api.exportAudit({from:this.query.from,to:this.query.to},t);e.finish(n),this.exported=this.outcome(n)}catch(e){this.exported={kind:`bad`,text:e instanceof R&&e.status===403?this.t(`audit.forbidden`):this.errorText(e).text}}finally{this.exporting=null}}outcome(e){if(e.gap===`sink-failed`)return{kind:`bad`,text:this.t(`audit.export.sink-failed`)};if(!e.complete||!e.verify){let t=this.t(`audit.export.gap.${e.gap??`no-verify-line`}`);return{kind:`bad`,text:this.t(`audit.export.incomplete`,{why:t})}}let t=e.upToSeq??`?`;return e.verify.intact?{kind:`ok`,text:this.t(`audit.export.done`,{n:e.entries,seq:t})}:{kind:`warn`,text:this.t(`audit.export.broken`,{n:e.entries,seq:t,first:e.verify.firstBroken??`?`})}}form(){let e=this.t.bind(this),t=this.query,n=(e,t=0)=>{if(!e)return``;let n=new Date(e);return n.setDate(n.getDate()-t),`${n.getFullYear()}-${String(n.getMonth()+1).padStart(2,`0`)}-${String(n.getDate()).padStart(2,`0`)}`},r=(t,n,r,i=`text`,a)=>b`<label class="field">
        <span>${e(n)}</span>
        <input name=${t} type=${i} .value=${r} placeholder=${a?e(a):``} aria-description=${a?e(a):C} autocomplete="off" />
      </label>`;return b`<form class="search" part="search" role="search" aria-label=${e(`audit.search`)} @submit=${e=>this.submit(e)}>
      ${r(`changeSet`,`audit.change`,t.changeSet??``,`text`,`audit.change.hint`)}
      ${r(`record`,`audit.record`,t.record??``,`text`,`audit.record.hint`)}
      ${r(`actor`,`audit.actor`,t.actor??``,`text`,`audit.actor.hint`)}
      ${r(`from`,`audit.from`,n(t.from),`date`)} ${r(`to`,`audit.to`,n(t.to,1),`date`)}
      <div class="buttons">
        <button type="submit" class="btn primary" part="button button-primary" ?disabled=${this.loading}>
          ${this.loading?e(`audit.find.busy`):e(`audit.find`)}
        </button>
        <button type="button" class="btn" part="button" @click=${()=>void this.search({})}>${e(`audit.clear`)}</button>
      </div>
    </form>`}render(){let e=this.t.bind(this),t=this.words,n=this.items.length,r=e(n===1?`audit.count.one`:`audit.count.many`,{n});return b`<section class="audit" part="audit" aria-labelledby="h" @keydown=${e=>this.slash(e)}>
      <header class="head">
        <div id="h" class="title" role="heading" aria-level=${this.level}>${e(`audit.title`)}</div>
        <div class="tools">
          <button type="button" class="btn" part="button" ?disabled=${this.verifying} @click=${()=>void this.verify()}>
            ${this.verifying?e(`audit.verify.busy`):this.query.changeSet?e(`audit.verify.change`):e(`audit.verify`)}
          </button>
          <button type="button" class="btn" part="button" ?disabled=${this.exporting!==null} @click=${()=>void this.export()}>
            ${this.exporting===null?e(`audit.export`):e(`audit.export.busy`,{bytes:Ta(this.exporting)})}
          </button>
        </div>
      </header>
      ${this.form()}
      <div class="out">
        ${typeof this.verified==`object`&&this.verified?ki(t,this.verified):C}
        ${typeof this.verified==`string`?b`<p class="alert" role="alert">${this.verified}</p>`:C}
        ${this.exported?b`<p class="outcome" part="export-result" role="status" data-kind=${this.exported.kind}>${this.exported.text}</p>`:C}
        ${this.staffOnly?b`<p class="note" role="status">${e(`error.staff-only`)}</p>`:C}
        ${this.forbidden?b`<p class="note" role="status">${e(`audit.forbidden`)}</p>`:C}
        ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:C}
        ${!this.forbidden&&!this.staffOnly&&!this.error&&!this.loading?b`<p class="count" role="status">${n===0?e(`audit.empty`):this.next?e(`audit.count.more`,{count:r}):r}</p>`:C}
        ${n>0?Ei(t,this.items,typeof this.verified==`object`?this.verified:null,e=>this.openChange({changeId:e}),!0):C}
        ${this.next?b`<div class="more">
              <button type="button" class="btn" part="button" ?disabled=${this.loading} @click=${()=>void this.more()}>
                ${this.loading?e(`list.more.busy`):e(`list.more`)}
              </button>
            </div>`:C}
      </div>
    </section>`}};function Ta(e){return e<1024?`${e} B`:e<1048576?`${(e/1024).toFixed(0)} KB`:`${(e/1024/1024).toFixed(1)} MB`}W(`vetoable-audit`,wa);var Ea=class extends U{static styles=[G,Ui];static properties={mine:{type:Boolean,reflect:!0},agent:{reflect:!0},changeSet:{attribute:`change-set`,reflect:!0},limit:{type:Number},detail:{reflect:!0},selected:{reflect:!0},items:{state:!0},next:{state:!0},loading:{state:!0},loadingMore:{state:!0},error:{state:!0}};offLists=null;generation=0;constructor(){super(),this.mine=!1,this.agent=null,this.changeSet=null,this.limit=20,this.detail=`inline`,this.selected=null,this.items=[],this.next=null,this.loading=!0,this.loadingMore=!1,this.error=null}connectedCallback(){super.connectedCallback(),this.offLists=this.api.onListsChanged(()=>void this.refresh())}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null}willUpdate(e){(e.has(`mine`)||e.has(`agent`)||e.has(`changeSet`)||e.has(`limit`))&&this.refresh(!0)}query(e){let t=Math.floor(Number(this.limit)),n=t>=1?Math.min(t,100):20;return{mine:this.mine||void 0,agent:this.agent??void 0,changeSet:this.changeSet??void 0,cursor:e,limit:n}}async refresh(e=!1){let t=++this.generation;e&&(this.loading=!0,this.items=[],this.next=null);try{let e=await this.api.listAgentRuns(this.query());if(t!==this.generation)return;this.items=e.items,this.next=e.next,this.error=null,this.detail===`inline`&&!this.selected&&e.items[0]&&(this.selected=e.items[0].id)}catch(e){t===this.generation&&(this.error=this.readErrorText(e))}finally{t===this.generation&&(this.loading=!1)}}async more(){if(!this.next||this.loadingMore)return;this.loadingMore=!0;let e=this.generation;try{let t=await this.api.listAgentRuns(this.query(this.next));if(e!==this.generation)return;let n=new Set(this.items.map(e=>e.id));this.items=[...this.items,...t.items.filter(e=>!n.has(e.id))],this.next=t.next}catch(e){this.error=this.readErrorText(e)}finally{this.loadingMore=!1}}choose(e){this.emit(`vetoable-open-run`,{runId:e},!0)&&this.detail===`inline`&&(this.selected=e)}item(e){let t=this.words,n=t.t;return b`<li>
      <button type="button" class="item" part="item" aria-current=${this.selected===e.id?`true`:`false`} @click=${()=>this.choose(e.id)}>
        <span class="item-stage spark" aria-hidden="true">✦</span>
        <span class="item-main">
          <span class="item-title">${xi(t,e)}</span>
          ${e.lastStep?b`<span class="item-summary">${e.lastStep}</span>`:C}
          <span class="item-meta">
            <span>${n(e.kind===`trigger`?`runs.kind.trigger`:`runs.kind.chat`)}</span>
            <span>${n(e.steps===1?`runs.steps.one`:`runs.steps.many`,{n:e.steps})}</span>
            ${e.proposed.length>0?b`<span>${n(e.proposed.length===1?`runs.proposed.one`:`runs.proposed.many`,{n:e.proposed.length})}</span>`:C}
          </span>
        </span>
        <span class="item-side"><time class="time" datetime=${e.startedAt} title=${Q(e.startedAt)}>${Q(e.startedAt)}</time></span>
      </button>
    </li>`}render(){let e=this.t.bind(this),t=this.items.length,n=e(t===1?`runs.count.one`:`runs.count.many`,{n:t}),r=this.detail===`inline`;return b`<div class=${r?`wrap inline`:`wrap`}>
      <section class="list" part="list" aria-labelledby="h" aria-busy=${this.loading?`true`:`false`}>
        <header class="list-head">
          <div id="h" class="list-title" role="heading" aria-level=${this.level}>${e(this.mine?`runs.title.mine`:`runs.title`)}</div>
          ${this.loading?C:b`<p class="count" role="status">${this.next?e(`runs.count.more`,{count:n}):n}</p>`}
        </header>
        ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:C}
        ${this.loading?b`<p class="empty loading">${e(`loading`)}</p>`:t===0&&!this.error?b`<slot name="empty"><p class="empty">${e(`runs.empty`)}</p></slot>`:b`<ul aria-label=${e(`runs.title`)}>${this.items.map(e=>this.item(e))}</ul>`}
        ${this.next?b`<div class="more">
              <button type="button" class="btn" part="button" ?disabled=${this.loadingMore} @click=${()=>void this.more()}>
                ${this.loadingMore?e(`list.more.busy`):e(`list.more`)}
              </button>
            </div>`:C}
      </section>
      ${r&&this.selected?b`<vetoable-agent-run
            exportparts="run,title,step,step-user,step-assistant,raw,run-change,status,button"
            run-id=${this.selected}
            heading-level=${this.level}
            theme=${this.theme??C}
            base-url=${this.baseUrl??C}
          ></vetoable-agent-run>`:C}
    </div>`}};W(`vetoable-agent-runs`,Ea);var Da=o`
  .agents {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    padding: 22px 26px 12px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .body {
    display: grid;
    gap: 0;
  }
  @container (min-width: 820px) {
    .body.admin {
      grid-template-columns: minmax(240px, 1fr) 2fr;
    }
    .body.admin .profiles {
      border-right: 1px solid var(--_line);
      border-bottom: 0;
    }
  }
  .profiles {
    padding: 0 0 16px;
    border-bottom: 1px solid var(--_line);
  }
  .profiles ul {
    list-style: none;
    margin: 0;
    padding: 0 12px;
    display: grid;
    gap: 4px;
  }
  .profile {
    display: grid;
    gap: 4px;
    width: 100%;
    min-height: var(--_tap);
    padding: 12px 16px;
    border: 1px solid transparent;
    border-radius: var(--_radius);
    background: transparent;
    color: inherit;
    text-align: left;
    cursor: pointer;
  }
  .profile:hover {
    background: var(--_soft);
  }
  .profile[aria-current='true'] {
    border-color: var(--_accent);
  }
  .profile .name {
    font-weight: 500;
    font-size: var(--_row);
    line-height: 1.3;
    font-family: var(--_voice);
  }
  .profile .tag {
    justify-self: start;
  }
  .for {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    align-items: end;
    padding: 12px 26px 0;
  }
  .for label {
    display: grid;
    gap: 4px;
    flex: 1 1 10em;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .for input {
    min-height: var(--_tap);
    padding: 0 12px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_bg);
    color: var(--_ink);
    font-size: var(--_md);
    text-transform: none;
    letter-spacing: normal;
    min-width: 0;
  }
  .fingerprint {
    margin: 4px 0 0;
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
  }
  .part {
    padding: 0 26px 8px;
  }
  .sub {
    margin: 0;
    padding: 16px 26px 8px;
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.4;
    text-transform: uppercase;
    letter-spacing: 0.08em;
    color: var(--_muted);
  }
  .part .sub {
    padding-left: 0;
    padding-right: 0;
  }
  .plain,
  .entities,
  .fields {
    list-style: none;
    margin: 0;
    padding: 0;
  }
  .plain li,
  .entities > li {
    padding: 4px 0;
    overflow-wrap: anywhere;
  }
  .action-label {
    font-weight: 400;
    font-size: var(--_md);
    line-height: 1.55;
    font-family: var(--_voice);
  }
  .fields {
    padding-left: 16px;
  }
  .fields li {
    display: flex;
    flex-wrap: wrap;
    gap: 2px 8px;
    align-items: baseline;
    padding: 2px 0;
    font-size: var(--_sm);
  }
  .desc,
  .links {
    margin: 2px 0;
    font-size: var(--_sm);
  }
  .code-name {
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    overflow-wrap: anywhere;
  }
  .tag {
    display: inline-flex;
    padding: 2px 6px;
    border-radius: var(--_radius-code);
    border: 1px solid var(--_line);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1.2;
    color: var(--_muted);
  }
  .tag.need {
    color: var(--_accent);
    border-color: color-mix(in srgb, var(--_accent) 35%, var(--_line));
  }
  .tag.warn {
    border-color: color-mix(in srgb, var(--_warn) 35%, var(--_line));
    color: var(--_warn);
  }
  .tag.warn .mask {
    font-family: var(--_mono);
  }
  .not-visible li {
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .not-visible b {
    color: var(--_ink);
  }
  .part p {
    margin: 2px 0;
    font-size: var(--_sm);
  }
  .chips {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
  }
  .empty {
    margin: 0;
    padding: var(--_space);
    color: var(--_muted);
  }
  .alert {
    margin: 16px 26px;
    color: var(--_danger);
    font-weight: 600;
  }
  @container (max-width: 520px) {
    .head {
      padding: 16px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .part,
    .sub {
      padding-left: 16px;
      padding-right: 16px;
    }
    .for {
      padding: 12px 16px 0;
    }
    .alert {
      margin: 16px;
    }
  }
`,Oa=e=>e.join(`, `);function ka(e,t){let n=`agents.kind.${t}`,r=e.t(n);return r===n?t:r}function $(e,t,n){return b`<section class="part">
    <div class="sub" role="heading" aria-level=${e.level+1}>${e.t(t)}</div>
    ${n}
  </section>`}function Aa(e,t){let{t:n}=e,r=t.agent===`*`||t.profile==="default"?n(`agents.default`):t.agentName;return b`<article class="view" part="agent-view" aria-labelledby="vh">
    <header class="head">
      <div id="vh" class="title" part="title" role="heading" aria-level=${e.level}>${n(`agents.view.title`,{agent:r,person:t.actingForName})}</div>
      <p class="muted fingerprint">${n(`agents.view.fingerprint`,{hash:t.modelHash.slice(0,12)})}</p>
    </header>
    ${$(e,`agents.can-propose`,b`<ul class="plain">
        ${t.canPropose.map(e=>b`<li>
            <span class="action-label">${e.label}</span> <span class="muted code-name">${e.action}</span>
            <span class="tag need">${e.approvals===null?n(`agents.approvals.policy`):n(e.approvals===1?`agents.approvals.one`:`agents.approvals.many`,{n:e.approvals})}</span>
          </li>`)}
      </ul>`)}
    ${$(e,`agents.entities`,b`<ul class="entities">
        ${t.entities.map(e=>b`<li part="agent-entity">
            <div><b>${e.name}</b> ${e.readOnly?b`<span class="tag">${n(`agents.entity.read-only`)}</span>`:C}</div>
            ${e.description?b`<p class="muted desc">${e.description}</p>`:C}
            <ul class="fields">
              ${e.fields.map(e=>b`<li data-sensitive=${e.sensitive?`yes`:`no`}>
                  <span class="code-name">${e.name}</span>
                  ${e.sensitive?b`<span class="tag warn"><span class="mask" aria-hidden="true">***</span> ${n(`agents.field.sensitive`)}</span>`:C}
                  ${e.readOnly?b`<span class="tag">${n(`agents.field.read-only`)}</span>`:C}
                  ${e.description?b`<span class="muted">${e.description}</span>`:C}
                </li>`)}
            </ul>
            ${e.links.length>0?b`<p class="muted links">${n(`agents.links`,{list:Oa(e.links)})}</p>`:C}
          </li>`)}
      </ul>`)}
    ${$(e,`agents.not-visible`,t.notVisible.length===0?b`<p class="muted">${n(`agents.not-visible.none`)}</p>`:b`<ul class="plain not-visible" part="not-visible">
            ${t.notVisible.map(t=>b`<li>
                <b>${t.name}</b> <span class="tag">${ka(e,t.kind)}</span>
                — ${e.server(t.reason)}
              </li>`)}
          </ul>`)}
    ${$(e,`agents.ceiling`,b`<p>${t.ceiling.actions.length>0?n(`agents.may-ask`,{list:Oa(t.ceiling.actions)}):n(`agents.may-ask.none`)}</p>
        <p>${t.ceiling.entities===null?n(`agents.reads.all`):n(`agents.reads`,{list:Oa(t.ceiling.entities)})}</p>`)}
    ${$(e,`agents.tools`,b`<p class="code-name">${Oa(t.tools)}</p>`)}
    ${$(e,`agents.raw`,b`<div class="chips">
        ${kr(e,{tool:`describe_model`,args:null,result:t.raw.describeModel,ok:!0,outcome:null})}
        ${Object.entries(t.raw.describeEntity).map(([t,n])=>kr(e,{tool:`describe_entity`,args:JSON.stringify({entity:t}),result:n,ok:!0,outcome:Ar(e,n)}))}
      </div>`)}
  </article>`}var ja=`agent:assistant`,Ma=class extends U{static styles=[G,X,Da];static properties={agent:{reflect:!0},forWhom:{attribute:`for`,reflect:!0},profiles:{state:!0},admin:{state:!0},view:{state:!0},loading:{state:!0},error:{state:!0}};generation=0;constructor(){super(),this.agent=null,this.forWhom=null,this.profiles=[],this.admin=null,this.view=null,this.loading=!0,this.error=null}connectedCallback(){super.connectedCallback(),this.loadProfiles()}willUpdate(e){(e.has(`agent`)||e.has(`forWhom`))&&this.admin!==null&&this.loadView()}async loadProfiles(){let e=!1;try{e=(await this.api.meta())?.can.administer??!1}catch{e=!1}if(!e)this.admin=!1,this.profiles=[],this.agent??=ja,await this.loadView();else{try{this.profiles=await this.api.listAgents(),this.admin=!0,this.agent??=this.profiles.find(e=>e.id!==`*`)?.id??ja}catch(e){this.admin=!1,this.profiles=[],e instanceof R&&e.status===403||this.errorText(e),this.agent??=ja}await this.loadView()}}async loadView(){let e=++this.generation;this.loading=!0,this.error=null;try{let t=this.admin&&this.forWhom&&this.forWhom!==`me`?this.forWhom:void 0,n=await this.api.getAgentView(this.agent??ja,t);e===this.generation&&(this.view=n)}catch(t){if(e!==this.generation)return;this.view=null,this.error=t instanceof R&&t.status===404?this.t(`agents.gone`):t instanceof R&&t.status===403?this.admin&&this.forWhom&&this.forWhom!==`me`&&!await this.notStaff()?this.t(`agents.forbidden`):this.readErrorText(t):this.errorText(t).text}finally{e===this.generation&&(this.loading=!1)}}pickPerson(e){e.preventDefault();let t=String(new FormData(e.currentTarget).get(`for`)??``).trim();this.forWhom=t===``?null:t}profilesList(){let e=this.t.bind(this);return b`<section class="profiles" part="profiles" aria-labelledby="ph">
      <div id="ph" class="sub" role="heading" aria-level=${this.subLevel}>${e(`agents.profiles`)}</div>
      <ul>
        ${this.profiles.map(t=>{let n=b`<span class="name">${t.id===`*`?e(`agents.default.name`):t.name}</span>
            <span class="tag">${t.source==="default"?e(`agents.default.source`):e(`agents.declared`)}</span>
            <span class="muted">${t.actions.length>0?e(`agents.may-ask`,{list:t.actions.join(`, `)}):e(`agents.may-ask.none`)}</span>
            <span class="muted">${t.entities===null?e(`agents.reads.all`):e(`agents.reads`,{list:t.entities.join(`, `)})}</span>`;return b`<li>
            <button type="button" class="profile" part="profile" aria-current=${this.agent===t.id?`true`:`false`} @click=${()=>this.agent=t.id}>
              ${n}
            </button>
          </li>`})}
      </ul>
      <form class="for" @submit=${e=>this.pickPerson(e)}>
        <label>
          <span>${e(`agents.for`)}</span>
          <input name="for" .value=${this.forWhom&&this.forWhom!==`me`?this.forWhom:``} placeholder=${e(`agents.for.hint`)} autocomplete="off" />
        </label>
        <button type="submit" class="btn" part="button">${e(`agents.for.show`)}</button>
      </form>
    </section>`}render(){let e=this.t.bind(this),t={...this.words,server:e=>this.server(e),level:this.subLevel};return b`<div class="agents" part="agents">
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${e(`agents.title`)}</div>
      </header>
      <div class=${this.admin?`body admin`:`body`}>
        ${this.admin?this.profilesList():C}
        <div class="right" aria-busy=${this.loading?`true`:`false`}>
          ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:this.view?Aa(t,this.view):b`<p class="empty">${e(`loading`)}</p>`}
        </div>
      </div>
    </div>`}};W(`vetoable-agents`,Ma);var Na=o`
  .review {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 16px;
    align-items: baseline;
    justify-content: space-between;
    padding: 22px 26px 8px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .intro {
    margin: 0;
    padding: 0 26px 12px;
    font-size: var(--_sm);
    color: var(--_muted);
  }
  select {
    font: inherit;
    color: var(--_ink);
    background: var(--_bg);
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    padding: 4px 8px;
  }
  .scroll {
    overflow-x: auto;
  }
  table {
    width: 100%;
    border-collapse: collapse;
    font-size: var(--_sm);
  }
  caption {
    position: absolute;
    width: 1px;
    height: 1px;
    overflow: hidden;
    clip-path: inset(50%);
  }
  th,
  td {
    padding: 10px 14px;
    text-align: left;
    vertical-align: top;
    border-top: 1px solid var(--_line);
  }
  th:first-child,
  td:first-child {
    padding-left: 26px;
  }
  th:last-child,
  td:last-child {
    padding-right: 26px;
  }
  thead th {
    border-top: 0;
    font-size: var(--_xs);
    font-weight: 600;
    color: var(--_muted);
  }
  .num {
    font-variant-numeric: tabular-nums;
    white-space: nowrap;
  }
  .action {
    font-weight: 500;
    font-family: var(--_voice);
  }
  .who,
  .muted {
    display: block;
    font-size: var(--_xs);
    color: var(--_muted);
    font-weight: 400;
    font-family: inherit;
  }
  .right {
    display: flex;
    gap: 8px;
    align-items: center;
  }
  progress {
    appearance: none;
    width: 96px;
    height: 8px;
    border: 0;
    border-radius: 4px;
    overflow: hidden;
    background: var(--_line);
    color: var(--_accent);
  }
  progress::-webkit-progress-bar {
    background: var(--_line);
  }
  progress::-webkit-progress-value {
    background: var(--_accent);
  }
  progress::-moz-progress-bar {
    background: var(--_accent);
  }
  .linkish {
    padding: 0;
    border: 0;
    background: none;
    font: inherit;
    font-size: var(--_xs);
    color: var(--_accent);
    cursor: pointer;
    text-decoration: underline;
  }
  .reasons {
    margin: 8px 0 0;
    padding: 0;
    list-style: none;
    display: grid;
    gap: 8px;
    max-width: 52em;
  }
  .reasons .what {
    display: block;
    color: var(--_muted);
    font-size: var(--_xs);
  }
  .reasons .why {
    display: block;
    overflow-wrap: anywhere;
  }
  .empty,
  .alert {
    margin: 0;
    padding: 22px 26px;
    color: var(--_muted);
  }
  .alert {
    color: var(--_danger, var(--_ink));
  }
`,Pa=[7,30,90],Fa=864e5,Ia=class extends U{static styles=[G,Na];static properties={days:{type:Number,reflect:!0},record:{state:!0},opened:{state:!0},loading:{state:!0},error:{state:!0}};generation=0;constructor(){super(),this.days=30,this.record=null,this.opened=/* @__PURE__ */ new Set,this.loading=!0,this.error=null}willUpdate(e){e.has(`days`)&&this.load()}get window(){return Pa.includes(Number(this.days))?Number(this.days):30}async load(){let e=++this.generation;this.loading=!0,this.error=null;try{let t=Date.now(),n=await this.api.getReviewRecord({from:(/* @__PURE__ */ new Date(t-this.window*Fa)).toISOString(),to:new Date(t).toISOString()});e===this.generation&&(this.record=n)}catch(t){e===this.generation&&(this.error=this.readErrorText(t))}finally{e===this.generation&&(this.loading=!1)}}pick(e){this.days=Number(e.target.value)}toggle(e){let t=new Set(this.opened);t.delete(e)||t.add(e),this.opened=t}right(e,t){let n=this.t.bind(this);if(e.decided===0||e.rightFirstTime===null)return b`<span class="muted" part="count">${n(`review.right.none`)}</span>`;if(e.decided<t)return b`<span part="count" title=${n(`review.right.few`,{min:t})}>${n(`review.right.count`,{applied:e.applied,decided:e.decided})}</span>`;let r=Math.round(e.rightFirstTime*100);return b`<span class="right" part="bar"><progress max="100" .value=${r} aria-label=${n(`review.right.bar`,{pct:r})}></progress>
      <span class="num">${n(`review.right.pct`,{pct:r})}</span></span>`}reasonsButton(e,t){let n=this.t.bind(this);return e.rejected===0?C:e.reasons.length===0?b`<span class="muted" part="reasons-none">${n(`review.reasons.none`)}</span>`:b`<button type="button" class="linkish" part="reasons-toggle" aria-expanded=${this.opened.has(t)?`true`:`false`} aria-controls=${this.listId(e)} @click=${()=>this.toggle(t)}>
      ${n(`review.reasons`,{n:e.reasons.length})}</button>`}listId(e){return`reasons-${this.record.items.indexOf(e)}`}reasonsList(e,t){let n=this.t.bind(this);return!this.opened.has(t)||e.reasons.length===0?C:b`<tr part="reasons-row"><td colspan="6"><ul id=${this.listId(e)} class="reasons" part="reasons" aria-label=${n(`review.reasons.list`,{action:e.actionLabel})}>
      ${e.reasons.map(e=>b`<li part="reason"><span class="what">${n(`review.reason.by`,{by:e.by,when:Q(e.at)})} — ${e.title}</span>
          <span class="why">${e.reason.trim()===``?n(`review.reason.blank`):e.reason}</span></li>`)}
      ${e.moreReasons?b`<li class="muted">${n(`review.reasons.more`)}</li>`:C}
    </ul></td></tr>`}table(e){let t=this.t.bind(this),n=new Set(e.items.map(e=>e.agent)).size>1;return b`<div class="scroll"><table part="table">
      <caption>${t(`review.table`)}</caption>
      <thead><tr>
        <th scope="col">${t(`review.col.action`)}</th><th scope="col">${t(`review.col.decided`)}</th><th scope="col">${t(`review.col.right`)}</th>
        <th scope="col">${t(`review.col.back`)}</th><th scope="col">${t(`review.col.redone`)}</th><th scope="col">${t(`review.col.reasons`)}</th>
      </tr></thead>
      <tbody>
        ${e.items.map(r=>{let i=`${r.agent}|${r.action}`;return b`<tr part="row">
            <th scope="row"><span class="action">${r.actionLabel}</span>${n?b`<span class="who">${r.agentName}</span>`:C}</th>
            <td class="num" part="decided">${r.decided} ${r.waiting>0?b`<span class="muted">${t(`review.waiting`,{n:r.waiting})}</span>`:C}</td>
            <td>${this.right(r,e.minDecided)}</td>
            <td class="num" part="taken-back">${r.takenBack}</td>
            <td class="num" part="redone">${r.redone}</td>
            <td>${this.reasonsButton(r,i)}</td>
          </tr>${this.reasonsList(r,i)}`})}
      </tbody>
    </table></div>`}render(){let e=this.t.bind(this),t=this.record;return b`<div class="review" part="review" aria-busy=${this.loading?`true`:`false`}>
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${e(`review.title`)}</div>
        <label part="window"><span class="muted">${e(`review.window`)}</span>
          <select @change=${e=>this.pick(e)}>
            ${Pa.map(t=>b`<option value=${t} ?selected=${t===this.window}>${e(`review.window.${t}`)}</option>`)}
          </select>
        </label>
      </header>
      <p class="intro">${e(`review.intro`)}</p>
      ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:t===null?b`<p class="empty">${e(`review.loading`)}</p>`:t.items.length===0?b`<p class="empty" part="empty">${e(`review.empty`)}</p>`:this.table(t)}
    </div>`}};W(`vetoable-review-record`,Ia);var La=o`
  .settings {
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    padding: 22px 26px 8px;
  }
  .title {
    margin: 0;
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .intro,
  .about {
    margin: 6px 0 0;
    font-size: var(--_sm);
    color: var(--_muted);
    max-width: 62em;
  }
  .attention {
    margin: 12px 26px 4px;
    padding: 14px 16px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius);
    background: var(--_soft);
  }
  .attention.has-warning {
    border-color: color-mix(in srgb, var(--_warn) 45%, var(--_line));
    background: var(--_warn-bg);
  }
  .attention-title {
    margin: 0 0 8px;
    font-weight: 600;
  }
  .attention ul {
    margin: 0;
    padding: 0;
    list-style: none;
    display: grid;
    gap: 8px;
  }
  .attention li {
    display: grid;
    grid-template-columns: 5.5em minmax(0, 1fr);
    gap: 4px 12px;
    font-size: var(--_sm);
    overflow-wrap: anywhere;
  }
  .kind {
    font-size: var(--_xs);
    font-weight: 600;
    color: var(--_muted);
  }
  .kind[data-kind='warning'] {
    color: var(--_warn-ink);
  }
  .quiet {
    margin: 0;
    color: var(--_muted);
    font-size: var(--_sm);
  }
  .find {
    display: flex;
    flex-wrap: wrap;
    gap: 8px 14px;
    align-items: center;
    padding: 14px 26px;
  }
  .find label {
    font-size: var(--_sm);
    font-weight: 600;
  }
  .find input {
    flex: 1 1 14em;
    min-width: 0;
    max-width: 28em;
    min-height: var(--_tap);
    box-sizing: border-box;
    padding: 0 12px;
    font: inherit;
    color: var(--_ink);
    background: var(--_bg);
    border: 1px solid var(--_muted);
    border-radius: var(--_radius-code);
  }
  .find input:focus-visible,
  summary:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  .count {
    font-size: var(--_sm);
    color: var(--_muted);
  }
  details {
    border-top: 1px solid var(--_line);
  }
  summary {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 12px;
    align-items: baseline;
    min-height: var(--_tap);
    box-sizing: border-box;
    padding: 12px 26px;
    cursor: pointer;
    list-style: none;
  }
  summary::-webkit-details-marker {
    display: none;
  }
  summary::before {
    content: '▸';
    color: var(--_muted);
    width: 1em;
  }
  details[open] > summary::before {
    content: '▾';
  }
  summary:hover {
    background: var(--_soft);
  }
  .group-title {
    font-weight: 600;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
  }
  .group-count {
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .body {
    padding: 0 26px 18px;
  }
  .about {
    margin: 0 0 10px;
  }
  .section-title {
    margin: 18px 0 2px;
    font-weight: 600;
    font-size: var(--_sm);
  }
  dl {
    margin: 0;
  }
  .item {
    display: grid;
    grid-template-columns: minmax(0, 5fr) minmax(0, 7fr);
    gap: 4px 20px;
    padding: 10px 0;
    border-top: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    font-size: var(--_sm);
  }
  dl > .item:first-child {
    border-top: 0;
  }
  dt {
    color: var(--_muted);
    overflow-wrap: anywhere;
  }
  dd {
    margin: 0;
    min-width: 0;
    overflow-wrap: anywhere;
  }
  .value {
    display: block;
    color: var(--_ink);
  }
  .values {
    margin: 4px 0 0;
    padding: 0;
    list-style: none;
    display: flex;
    flex-wrap: wrap;
    gap: 4px 6px;
  }
  .values li {
    padding: 1px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    background: var(--_soft);
    font-size: var(--_xs);
  }
  .values li.more {
    border-color: transparent;
    background: none;
    color: var(--_muted);
  }
  .meta {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 10px;
    margin-top: 4px;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .protects {
    padding: 0 6px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-code);
    color: var(--_muted);
    white-space: nowrap;
  }
  .empty,
  .alert {
    margin: 0;
    padding: 22px 26px;
    color: var(--_muted);
  }
  .alert {
    color: var(--_danger, var(--_ink));
  }
  @container (max-width: 520px) {
    .head,
    .find,
    summary {
      padding-left: 14px;
      padding-right: 14px;
    }
    .attention {
      margin-left: 14px;
      margin-right: 14px;
    }
    .body {
      padding: 0 14px 14px;
    }
    .item,
    .attention li {
      grid-template-columns: minmax(0, 1fr);
    }
  }
`,Ra=[`code`,`attribute`,`vetoable.json`,`appsettings`,`policy`,`default`,`fixed`];function za(e,t,n=``){if(t.length===0)return!0;let r=[e.label,e.value,...e.values??[],n].join(` `).toLowerCase();return t.every(e=>r.includes(e))}function Ba(e,t){let n=t.toLowerCase().split(/\s+/).filter(e=>e!==``);if(n.length===0)return e;let r=e.items.filter(t=>za(t,n,e.title)),i=e.sections.map(t=>({...t,items:t.items.filter(r=>za(r,n,`${e.title} ${t.title}`))})).filter(e=>e.items.length>0);return r.length+i.length===0?null:{...e,items:r,sections:i}}var Va=e=>e.items.length+e.sections.reduce((e,t)=>e+t.items.length,0),Ha=class extends U{static styles=[G,La];static properties={filter:{},view:{state:!0},opened:{state:!0},loading:{state:!0},error:{state:!0}};generation=0;constructor(){super(),this.filter=``,this.view=null,this.opened=/* @__PURE__ */ new Set,this.loading=!0,this.error=null}connectedCallback(){super.connectedCallback(),this.load()}async load(){let e=++this.generation;this.loading=!0,this.error=null;try{let t=await this.api.getSettings();e===this.generation&&(this.view=t)}catch(t){e===this.generation&&(this.error=this.readErrorText(t))}finally{e===this.generation&&(this.loading=!1)}}toggled(e,t){let n=t.currentTarget.open;if(n===this.opened.has(e))return;let r=new Set(this.opened);n?r.add(e):r.delete(e),this.opened=r}source(e){return Ra.includes(e)?this.t(`settings.source.${e}`):e}item(e){let t=this.t.bind(this);return b`<div class="item" part="item" data-id=${e.id}>
      <dt>${e.label}</dt>
      <dd>
        <span class="value" part="value">${e.value}</span>
        ${e.values&&e.values.length+e.more>0?b`<ul class="values" part="values">
              ${e.values.map(e=>b`<li>${e}</li>`)}
              ${e.more>0?b`<li class="more" part="more">${t(`settings.more`,{n:e.more})}</li>`:C}
            </ul>`:C}
        <span class="meta">
          <span part="source">${t(`settings.source`)} ${this.source(e.source)}</span>
          ${e.protects?b`<span class="protects" part="protects">${t(`settings.protects`)}</span>`:C}
        </span>
      </dd>
    </div>`}group(e,t){let n=this.t.bind(this),r=Va(e),i=t||this.opened.has(e.id);return b`<details part="group" data-group=${e.id} ?open=${i} @toggle=${n=>t?void 0:this.toggled(e.id,n)}>
      <summary><span class="group-title" role="heading" aria-level=${this.subLevel}>${e.title}</span>
        <span class="group-count">${r===1?n(`settings.count.one`):n(`settings.count.many`,{n:r})}</span></summary>
      <div class="body">
        ${e.about?b`<p class="about">${e.about}</p>`:C}
        ${e.items.length>0?b`<dl>${e.items.map(e=>this.item(e))}</dl>`:C}
        ${e.sections.map(e=>b`<div class="section" part="section" data-section=${e.id}>
            <div class="section-title" role="heading" aria-level=${Math.min(6,this.subLevel+1)}>${e.title}</div>
            <dl>${e.items.map(e=>this.item(e))}</dl>
          </div>`)}
      </div>
    </details>`}attention(e){let t=this.t.bind(this);return b`<section class="attention ${e.attention.some(e=>e.kind===`warning`)?`has-warning`:``}" part="attention" aria-labelledby="attention-title">
      <div class="attention-title" id="attention-title" role="heading" aria-level=${this.subLevel}>${t(`settings.attention`)}</div>
      ${e.attention.length===0?b`<p class="quiet" part="attention-none">${t(`settings.attention.none`)}</p>`:b`<ul>
            ${e.attention.map(e=>b`<li part="attention-item" data-kind=${e.kind}><span class="kind" data-kind=${e.kind}>${t(`settings.attention.${e.kind}`)}</span><span>${e.text}</span></li>`)}
          </ul>`}
    </section>`}body(e){let t=this.t.bind(this),n=this.filter.trim(),r=e.groups.map(e=>Ba(e,n)).filter(e=>e!==null),i=r.reduce((e,t)=>e+Va(t),0);return b`${this.attention(e)}
      <div class="find" part="find">
        <label for="find">${t(`settings.filter`)}</label>
        <input id="find" type="search" autocomplete="off" spellcheck="false" placeholder=${t(`settings.filter.hint`)} .value=${this.filter}
          @input=${e=>this.filter=e.target.value} />
        <span class="count" part="count" role="status">${n===``?C:i===0?t(`settings.filter.none`,{q:n}):i===1?t(`settings.filter.count.one`):t(`settings.filter.count.many`,{n:i})}</span>
      </div>
      ${r.map(e=>this.group(e,n!==``))}`}render(){let e=this.t.bind(this);return b`<div class="settings" part="settings" aria-busy=${this.loading?`true`:`false`}>
      <header class="head">
        <div class="title" role="heading" aria-level=${this.level}>${e(`settings.title`)}</div>
        <p class="intro">${e(`settings.intro`)}</p>
        <p class="intro" part="protects-about">${e(`settings.protects.about`)}</p>
      </header>
      ${this.error?b`<p class="alert" role="alert">${this.error}</p>`:this.view===null?b`<p class="empty">${e(`settings.loading`)}</p>`:this.body(this.view)}
    </div>`}};W(`vetoable-settings`,Ha);var Ua=4e3,Wa=20,Ga=()=>typeof crypto<`u`&&`randomUUID`in crypto?crypto.randomUUID():`m-${Date.now()}-${Math.random().toString(36).slice(2)}`,Ka=class extends U{static properties={conversationId:{attribute:`conversation-id`,reflect:!0},messages:{state:!0},outgoing:{state:!0},sending:{state:!0},loading:{state:!0},error:{state:!0}};newConversationButton(){return b`<button type="button" class="linkish new" part="new-conversation" aria-label=${this.t(`chat.new`)} ?disabled=${this.sending} @click=${()=>this.startOver()}>
      <span class="icon" aria-hidden="true">＋</span><span class="word">${this.t(`chat.new`)}</span>
    </button>`}pointer=!1;get closed(){return null}draft=``;laneTo=`end`;constructor(){super(),this.conversationId=null,this.messages=[],this.outgoing=null,this.sending=!1,this.loading=!1,this.error=null}connectedCallback(){super.connectedCallback(),this.conversationId?this.loadHistory(this.conversationId):this.current()}async current(){let e=this.remembered(),t;try{t=(await this.api.listConversations(1))[0]?.id??null}catch(e){if(!(e instanceof R&&e.status===404)){e instanceof R&&e.status===403||(this.error=this.errorText(e).text);return}t=void 0}if(this.conversationId)return;let n=t===void 0?e:t;n&&(this.conversationId=n,this.remember(n),this.loadHistory(n))}announceUpdate(){let e=this.messages.filter(e=>e.role!==`me`),t=[...new Set(e.flatMap(e=>e.parts).filter(e=>e.kind===`change-ref`&&e.changeSetId).map(e=>e.changeSetId))];this.emit(`vetoable-chat-update`,{conversationId:this.conversationId,answers:e.length,changeIds:t})}get storageKey(){return`vetoable-chat:${this.api.baseUrl}`}remembered(){try{return sessionStorage.getItem(this.storageKey)}catch{return null}}remember(e){try{e?sessionStorage.setItem(this.storageKey,e):sessionStorage.removeItem(this.storageKey)}catch{}}async loadHistory(e){this.loading=!0,this.error=null;try{let t=null,n=[];for(let r=0;r<Wa;r++){let r=await this.api.listChatMessages(e,{cursor:t,limit:100});if(n.push(...r.items),t=r.next,!t)break}e===this.conversationId&&(this.messages=n,this.laneTo=`end`,this.announceUpdate())}catch(e){e instanceof R&&e.status===404?this.forget():this.error=this.errorText(e).text}finally{this.loading=!1}}forget(){this.conversationId=null,this.messages=[],this.laneTo=`end`,this.remember(null)}submit(e){if(e instanceof KeyboardEvent&&(e.key!==`Enter`||e.shiftKey||e.isComposing))return;e.preventDefault();let t=this.draft.trim();if(!t||this.sending||this.closed)return;if(t.length>Ua){this.error=this.t(`chat.error.too-long`);return}let n=this.outgoing?.error&&this.outgoing.text===t;this.deliver(e,n?{...this.outgoing,error:null}:{clientMessageId:Ga(),text:t,error:null})}retry(e){this.outgoing&&!this.sending&&this.deliver(e,{...this.outgoing,error:null})}deliver(e,t){this.outgoing=t,this.sending=!0,this.laneTo=`end`,this.error=null;let n;try{n=On(e,()=>this.api.sendChatMessage(this.conversationId,t.text,t.clientMessageId))}catch(e){n=Promise.reject(e)}n.then(e=>this.received(e,t),e=>this.failed(e,t)).finally(()=>{this.sending=!1})}received(e,t){(e.conversation||e.conversationId!==this.conversationId)&&(this.conversationId=e.conversationId,this.remember(e.conversationId),this.emit(`vetoable-conversation`,{conversationId:e.conversationId}));let n=new Set(this.messages.map(e=>e.id));this.messages=[...this.messages,...e.messages.filter(e=>!n.has(e.id))],this.laneTo=`turn`,this.announceUpdate(),this.outgoing=null,this.draft=``;let r=this.renderRoot.querySelector(`textarea`);r&&(r.value=``),this.emit(`vetoable-message-sent`,{conversationId:e.conversationId,clientMessageId:t.clientMessageId})}failed(e,t){let n;if(e instanceof R&&[`conflict`,`rate-limited`,`too-many-requests`,`unavailable`,`forbidden`,`not-found`].includes(e.code)){let t=e.code===`too-many-requests`?`rate-limited`:e.code;n=this.t(`chat.error.${t}`),this.emit(`vetoable-error`,{code:e.code,status:e.status,traceId:e.traceId}),e.code===`not-found`&&this.forget()}else n=this.errorText(e).text;this.outgoing={...t,error:n}}newConversation(){this.startOver()}startOver(){this.forget(),this.outgoing=null,this.error=null}updated(){let e=this.renderRoot.querySelector(`.lane`),t=this.laneTo;if(!e||!t||t===`turn`&&this.sending)return;this.laneTo=null;let n=e.querySelector(`:scope > .spacer`);n?.removeAttribute(`style`);let r=t===`turn`?this.newTurn(e):null;if(!r){e.scrollTop=e.scrollHeight;return}let i=parseFloat(getComputedStyle(e).rowGap)||16,a=Math.max(0,r.getBoundingClientRect().top-e.getBoundingClientRect().top+e.scrollTop-Math.min(8,i/2)),o=a+e.clientHeight-e.scrollHeight;n&&o>0&&(n.style.height=`${Math.ceil(o)}px`),e.scrollTop=a}newTurn(e){let t=[...e.querySelectorAll(`:scope > [data-role=me]`)].at(-1)?.nextElementSibling;return t&&t.getAttribute(`data-role`)!==`me`&&!t.classList.contains(`spacer`)?t:null}renderTurn(e){return e.map(e=>this.message(e))}renderPending(){return b`<div class="quiet thinking" part="status">${this.t(`chat.thinking`)}</div>`}turns(){let e=[],t=[],n=()=>{t.length>0&&e.push(this.renderTurn(t)),t=[]};for(let r of this.messages)r.role===`me`?(n(),e.push(this.message(r))):t.push(r);return n(),e}message(e){let t={t:this.t.bind(this),message:e},n=t=>e.role===`me`?0:t===`step`?1:t===`change-ref`?2:0,r=[...e.parts].sort((e,t)=>n(e.kind)-n(t.kind)).map(e=>this.parts[e.kind]?.(e,t)??C),i=e.role===`me`?this.t(`chat.you`):this.t(`chat.assistant`);return e.role===`me`?b`<div class="msg" data-role="me" part="message bubble-me"><span class="vh">${i}: </span>${r}</div>`:b`<div class="msg" data-role=${e.role} part="message bubble-ai">
      <span class="mark" role="img" aria-label=${this.t(`ai.badge.label`)}>✦</span>
      <div class="said"><span class="vh">${i}: </span>${r}</div>
    </div>`}render(){let e=this.t.bind(this),t=this.outgoing;return b`<section class="chat" part="chat" aria-label=${e(`chat.title`)}>
      ${this.renderHeader()}
      <div class="lane" role="log" aria-live="polite" aria-label=${e(`chat.log`)} aria-busy=${this.loading||this.sending?`true`:`false`}>
        ${this.loading?b`<div class="quiet">${e(`chat.history`)}</div>`:C}
        ${!this.loading&&this.messages.length===0&&!t?b`<div class="quiet">${e(`chat.empty`)}</div>`:C}
        ${this.turns()}
        ${t?b`<div class="msg" data-role="me" data-state=${t.error?`failed`:`sending`} part="message bubble-me">
              <p class="text">${t.text}</p>
              ${t.error?b`<p class="failed" role="alert">${e(`chat.not-sent`)} ${t.error}</p>
                    <button type="button" class="btn" part="button" data-action="sendChatMessage" ?disabled=${this.sending} @click=${e=>this.retry(e)}>
                      ${e(`chat.retry`)}
                    </button>`:C}
            </div>`:C}
        ${this.sending?this.renderPending():C}
        <div class="spacer" aria-hidden="true"></div>
      </div>
      ${this.error?b`<p class="failed" role="alert">${this.error}</p>`:C}
      ${this.closed?b`<p class="failed" role="status">${this.closed}</p>`:C}
      <form class="composer" part="composer" @submit=${e=>e.preventDefault()}>
        <label class="vh" for="msg">${e(`chat.input`)}</label>
        <div class="input-row" part="input-row">
          <textarea
            id="msg"
            rows="2"
            maxlength=${Ua}
            data-action="sendChatMessage"
            placeholder=${e(`chat.placeholder`)}
            aria-describedby="hint"
            ?disabled=${this.connection===`offline`||!!this.closed}
            @pointerdown=${()=>this.pointer=!0}
            @focus=${e=>{e.target.toggleAttribute(`data-keyboard`,!this.pointer),this.pointer=!1}}
            @blur=${e=>e.target.removeAttribute(`data-keyboard`)}
            @input=${e=>this.draft=e.target.value}
            @keydown=${e=>this.submit(e)}
          ></textarea>
          <button type="button" class="send" part="send button-primary" data-action="sendChatMessage" aria-label=${this.sending?e(`chat.sending`):e(`chat.send`)} ?disabled=${this.sending||this.connection===`offline`||!!this.closed} @click=${e=>this.submit(e)}>
            <span aria-hidden="true">↑</span>
          </button>
        </div>
        <p id="hint" class="hint" part="hint">${e(`chat.hint`)}</p>
      </form>
    </section>`}},qa=/(\*\*|__)(?=\S)([^\n]*?\S)\1|(?<![\w*])\*(?=[^\s*])([^*\n]*?[^\s*])\*(?![\w*])|(?<![\w_])_(?=[^\s_])([^_\n]*?[^\s_])_(?![\w_])/g;function Ja(e){let t=[],n=0;for(let r of e.matchAll(qa))r.index>n&&t.push(e.slice(n,r.index)),t.push(r[2]===void 0?b`<em>${r[3]??r[4]}</em>`:b`<strong>${r[2]}</strong>`),n=r.index+r[0].length;return n<e.length&&t.push(e.slice(n)),t}function Ya(e){let t=e.split(`
`),n=[];return t.forEach((e,r)=>{let i=e,a=/^(\s*)[-*+]\s+(?=\S)/.exec(i);i=a?`${a[1]}• ${i.slice(a[0].length)}`:i.replace(/^(\s*)#{1,6}\s+(?=\S)/,`$1`),n.push(...Ja(i)),r<t.length-1&&n.push(`
`)}),n}var Xa={text:(e,{message:t})=>b`<p class="text" part="chat-text">${t.role===`me`?e.text??``:Ya(e.text??``)}</p>`,notice:e=>b`<p class="notice" part="chat-notice">${e.text??``}</p>`,"request-status":(e,{t})=>b`<p class="notice" part="chat-request">${t(`chat.request`,{id:e.requestId??``,status:e.status??``})}</p>`},Za={"change-ref":e=>e.changeSetId?b`<vetoable-change
          class="ref"
          compact
          heading-level="3"
          change-id=${e.changeSetId}
          exportparts="card,title,status,diff,actions,button,button-primary,agent-work,run-link"
        ></vetoable-change>`:b``,step:e=>b`<span class="step" part="chat-step"><span class="fn">${e.name??``}</span>${e.summary?b` ${e.summary}`:``}</span>`},Qa=o`
  .chat {
    display: flex;
    flex-direction: column;
    max-height: var(--vt-chat-height, 640px);
    border: 1px solid color-mix(in srgb, var(--_line) 60%, transparent);
    border-radius: var(--_radius-card);
    background: var(--_bg);
    box-shadow: var(--_shadow);
    overflow: hidden;
  }
  .head {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 16px;
    align-items: baseline;
    justify-content: space-between;
    padding: 16px 22px 12px;
    border-bottom: 1px solid var(--_line);
  }
  .title {
    font-weight: 500;
    font-size: var(--_lg);
    line-height: 1.25;
    font-family: var(--_voice);
    letter-spacing: -0.01em;
  }
  .links {
    display: flex;
    flex-wrap: wrap;
    gap: 4px 16px;
    font-size: var(--_sm);
  }
  .lane {
    list-style: none;
    margin: 0;
    padding: 22px;
    display: flex;
    flex-direction: column;
    gap: 16px;
    overflow-y: auto;
    /* The end of the lane is not the page's: a wheel or a swipe past it does not scroll the host behind (review 15.12). */
    overscroll-behavior: contain;
    flex: 1 1 auto;
    min-height: 8em;
  }
  .lane > .spacer {
    flex: none;
    margin-top: -16px; /* the gap before it: an empty spacer takes no room */
    height: 0;
    pointer-events: none;
  }
  .msg {
    overflow-wrap: anywhere;
  }
  /* A person: a bubble on the right (polish 2). */
  .msg[data-role='me'] {
    align-self: flex-end;
    max-width: 82%;
    padding: 9px 13px;
    border-radius: 16px 16px 6px 16px;
    line-height: 1.45;
    background: var(--_soft);
  }
  .msg[data-role='assistant'] {
    align-self: stretch;
    display: grid;
    grid-template-columns: 24px minmax(0, 1fr);
    gap: 10px;
  }
  /* The AI: no bubble, its ✦ in a 24 px circle (polish 1). */
  .msg .mark {
    width: 24px;
    height: 24px;
    margin-top: 2px;
    border-radius: 50%;
    display: grid;
    place-items: center;
    background: var(--_voice-bg);
    color: var(--_ai);
    font-weight: 600;
    font-size: var(--_xs);
    line-height: 1;
  }
  .msg .said {
    min-width: 0;
  }
  .msg[data-state='sending'] {
    opacity: 0.7;
  }
  .msg[data-state='failed'] {
    box-shadow: inset 0 0 0 1px var(--_danger);
  }
  .text {
    margin: 0;
    white-space: pre-wrap;
  }
  .msg[data-role='assistant'] .text {
    font-weight: 400;
    font-size: var(--_voice-size);
    line-height: 1.5;
    font-family: var(--_voice);
  }
  .text + .text,
  .notice {
    margin: 8px 0 0;
  }
  .notice {
    font-size: var(--_sm);
    color: var(--_muted);
  }
  .steps {
    display: flex;
    flex-wrap: wrap;
    gap: 8px;
    margin: 8px 0 0;
  }
  .step {
    display: inline-flex;
    gap: 8px;
    align-items: center;
    padding: 4px 12px 4px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-chip);
    background: var(--_soft);
    font-size: var(--_xs);
    line-height: 1.4;
    font-family: var(--_mono);
    color: var(--_muted);
    margin: 8px 8px 0 0;
  }
  .step .fn {
    color: var(--_accent);
  }
  .ref {
    display: block;
    margin: 12px 0 0;
  }
  /* One turn, one block (spec §4, 14.12): the answer, the cards, a refusal, the work - in that order. */
  .turn .answer:empty {
    display: none;
  }
  .working {
    margin: 0;
    font-family: var(--_voice);
    font-size: var(--_voice-size);
    font-style: italic;
    line-height: 1.5;
    color: var(--_muted);
  }
  /* Three dots in turn, 1.2 s (polish 8); still with reduced motion. */
  .dots span {
    display: inline-block;
    animation: vt-dot 1.2s infinite both;
  }
  .dots span:nth-child(2) {
    animation-delay: 0.15s;
  }
  .dots span:nth-child(3) {
    animation-delay: 0.3s;
  }
  @keyframes vt-dot {
    0%,
    80%,
    100% {
      opacity: 0.25;
    }
    40% {
      opacity: 1;
    }
  }
  @media (prefers-reduced-motion: reduce) {
    .dots span {
      animation: none;
      opacity: 0.6;
    }
  }
  .refused {
    margin: 10px 0 0;
    font-size: var(--_sm);
    color: var(--_danger);
  }
  .work {
    margin: 10px 0 0;
  }
  .work-line {
    all: unset;
    cursor: pointer;
    font-family: var(--vt-font, inherit);
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .work-line:hover {
    color: var(--_ink);
  }
  .work-line:focus-visible,
  .ref-chip:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
    border-radius: 4px;
  }
  .in-inbox {
    display: inline-flex;
    align-items: center;
    min-height: 24px;
    padding: 4px 0;
    color: var(--_ink);
    font-size: var(--_sm);
    text-decoration: underline;
    text-decoration-color: var(--_line);
    text-underline-offset: 3px;
    white-space: nowrap;
  }
  .in-inbox:hover {
    text-decoration-color: var(--_ink);
  }
  .ref-chip {
    all: unset;
    cursor: pointer;
    display: inline;
    padding: 1px 8px;
    border: 1px solid var(--_line);
    border-radius: var(--_radius-chip);
    background: var(--_soft);
    font-family: var(--vt-font, inherit);
    font-size: 0.85em;
    color: var(--_ink);
    white-space: normal;
  }
  .quiet {
    align-self: center;
    font-size: var(--_sm);
    color: var(--_muted);
    text-align: center;
  }
  .failed {
    margin: 8px 0;
    color: var(--_danger);
    font-weight: 600;
  }
  .chat > .failed {
    padding: 0 22px;
  }
  .composer {
    display: grid;
    gap: 6px;
    padding: 10px 12px 12px;
    border-top: 1px solid var(--_line);
  }
  /* The box: a 14 px frame with the round Send inside; on focus an accent frame and a 3 px ring (polish 9). */
  .input-row {
    display: flex;
    align-items: flex-end;
    gap: 8px;
    padding: 6px 6px 6px 12px;
    border: 1px solid var(--_line);
    border-radius: 14px;
    background: var(--_bg);
  }
  .input-row:focus-within {
    border-color: var(--_accent);
    box-shadow: 0 0 0 3px color-mix(in srgb, var(--_accent) 18%, transparent);
  }
  textarea {
    flex: 1;
    min-height: 44px;
    padding: 6px 0;
    border: 0;
    outline: 0;
    background: transparent;
    color: var(--_ink);
    font: inherit;
    resize: none;
  }
  /* The box carries the focus (its accent frame and ring): no second outline inside it. */
  textarea:focus,
  textarea:focus-visible {
    outline: none;
  }
  /* Send: a round 32 px ↑ inside the box (the accent; the host's ink in host-blend). */
  .send {
    flex: none;
    display: grid;
    place-items: center;
    width: 32px;
    height: 32px;
    border: 0;
    border-radius: 50%;
    background: var(--_accent);
    color: var(--_on-accent);
    font-size: var(--_md);
    font-weight: 700;
    cursor: pointer;
  }
  .send:disabled {
    opacity: 0.45;
    cursor: default;
  }
  .send:focus-visible {
    outline: 2px solid var(--_accent);
    outline-offset: 2px;
  }
  /* The Enter hint: small, below, only while the box has the keyboard's focus. */
  .hint {
    display: none;
    margin: 0;
    font-size: var(--_xs);
    color: var(--_muted);
  }
  .composer:focus-within .hint {
    display: block;
  }
  /* New conversation: a quiet action in the header; an icon with its name on a phone. */
  .new {
    display: inline-flex;
    gap: 4px;
    align-items: center;
    min-height: var(--_tap);
    font-size: var(--_sm);
  }
  .new .icon {
    display: none;
  }
  @container (max-width: 520px) {
    .head {
      padding: 12px 16px 8px;
    }
    .title {
      font-size: var(--_lg-phone);
    }
    .lane {
      padding: 16px;
    }
    .msg[data-role='assistant'] .text {
      font-size: var(--_voice-phone);
    }
    .composer {
      padding: 12px 16px 16px;
    }
    .new .word {
      display: none;
    }
    .new .icon {
      display: inline;
      font-size: var(--_lg);
    }
  }
`,$a=/* @__PURE__ */ new Set([`describe_model`,`describe_entity`,`query`,`get`,`ask_user`]);function eo(e){return e.replace(/([a-z0-9])([A-Z])/g,`$1 $2`).replace(/[_-]+/g,` `).trim().toLowerCase()}function to(e,t){let n=t[t.length-1];return n?n.name===`describe_model`?e(`chat.working.model`):$a.has(n.name??``)?n.summary?e(`chat.working.entity`,{entity:eo(n.summary)}):e(`chat.working.reads`):e(`chat.working.change`):e(`chat.working`)}function no(e,t){let n=[...t].reverse().find(e=>$a.has(e.name??``)&&e.name!==`ask_user`);return`${n?n.name===`describe_model`?e(`chat.work.model`):n.summary?e(`chat.work.entity`,{entity:eo(n.summary)}):e(`chat.work.reads`):t.some(e=>!$a.has(e.name??``))?e(`chat.work.change`):e(`chat.work.other`)} · ${e(t.length===1?`chat.work.steps.one`:`chat.work.steps.many`,{n:t.length})}`}function ro(e,t){if(t.length===0)return[e];let n=t.map(e=>e.replace(/[.*+?^${}()|[\]\\]/g,`\\$&`)),r=[],i=0;for(let a of e.matchAll(new RegExp(n.join(`|`),`gi`)))a.index>i&&r.push(e.slice(i,a.index)),r.push({id:t.find(e=>e.toLowerCase()===a[0].toLowerCase())}),i=a.index+a[0].length;return i<e.length&&r.push(e.slice(i)),r}function io(e){let t=e.flatMap(e=>e.parts),n=e=>t.filter(t=>t.kind===e),r=[...new Set(n(`change-ref`).map(e=>e.changeSetId).filter(e=>!!e))];return{texts:n(`text`),notices:n(`notice`),refs:r,steps:n(`step`),refused:n(`refused`)}}function ao(e,t){if(!t.changeSetId||!t.status)return t.text??``;let n=`chat.notice.what.${t.status}`,r=e.t(n),i=e.title(t.changeSetId)?.replace(/\s*·?\s*#[^\s·]+$/,``);return i&&r!==n?e.t(`chat.notice.change`,{title:i,what:r}):t.text??``}function oo(e,t){let{t:n}=e,r=io(t),i=t=>b`<p class="text" part="chat-text">${ro(t.text??``,r.refs).map(t=>typeof t==`string`?Ya(t):b`<button type="button" class="ref-chip" part="change-link" @click=${()=>e.open(t.id)}>↗ ${e.title(t.id)??n(`chat.change-link`)}</button>`)}</p>`,a=to(n,r.steps),[o,s=``]=a.split(`…`),c=e.live?b`<p class="working" part="chat-working" aria-live="polite" data-text=${a}>${o}<span class="vh">…</span><span class="dots" aria-hidden="true"><span>.</span><span>.</span><span>.</span></span>${s}</p>`:r.texts.length>0?r.texts.map(i):C;return b`<div class="msg turn" data-role="assistant" data-state=${e.live?`working`:`done`} part="message bubble-ai" aria-live=${e.live?`off`:C}>
    <span class="mark" role="img" aria-label=${e.aiLabel}>✦</span>
    <div class="said">
      <span class="vh">${e.who}: </span>
      ${r.notices.map(t=>ao(e,t)?b`<p class="notice" part="chat-notice">${ao(e,t)}</p>`:C)}
      <div class="answer" part="chat-answer">${c}</div>
      ${r.refs.length>0?b`<div class="cards">${r.refs.map(t=>b`<vetoable-change
              class="ref"
              compact
              status-sentence
              heading-level="3"
              change-id=${t}
              exportparts="card,title,status,status-sentence,diff,actions,button,button-primary,agent-work,run-link"
            >${e.inInbox?b`<a slot="actions-extra" class="in-inbox" part="open-in-inbox" href=${e.inInbox(t)}>${n(`chat.open-in-inbox`)} ↗</a>`:C}</vetoable-change>`)}</div>`:C}
      ${r.refused.map(e=>b`<p class="refused" part="chat-refused">✕ ${n(`chat.refused`,{text:e.text??``})}</p>`)}
      ${r.steps.length>0&&!e.live?b`<div class="work" part="chat-work">
            <button type="button" class="work-line" aria-expanded=${e.expanded?`true`:`false`} @click=${e.toggle}>
              ${no(n,r.steps)} <span aria-hidden="true">${e.expanded?`▾`:`▸`}</span>
            </button>
            ${e.expanded?b`<div class="steps">${r.steps.map(e=>b`<span class="step" part="chat-step"><span class="fn">${e.name??``}</span>${e.summary?b` ${e.summary}`:``}</span>`)}</div>`:C}
          </div>`:C}
    </div>
  </div>`}var so=class extends Ka{static styles=[G,Qa];static properties={consolePath:{attribute:`console-path`},meta:{state:!0},expanded:{state:!0},titles:{state:!0}};asked=/* @__PURE__ */ new Set;parts={...Xa,...Za};constructor(){super(),this.meta=null,this.consolePath=null,this.expanded=/* @__PURE__ */ new Set,this.titles=/* @__PURE__ */ new Map}turnContext(e,t){return{t:this.t.bind(this),who:this.t(`chat.assistant`),aiLabel:this.t(`ai.badge.label`),live:t,expanded:this.expanded.has(e),toggle:()=>{let t=new Set(this.expanded);t.delete(e)||t.add(e),this.expanded=t},title:e=>this.cardTitle(e),open:e=>this.openChange({changeId:e}),inInbox:this.consolePath?e=>`${this.consolePath.replace(/\/+$/,``)}#/inbox/${encodeURIComponent(e)}`:null}}cardTitle(e){let t=this.titles.get(e);return t===void 0?(this.asked.has(e)||(this.asked.add(e),this.api.getChangeSet(e).then(t=>this.titles=new Map(this.titles).set(e,J(this.words,t,V)),()=>void 0)),null):t}renderTurn(e){return oo(this.turnContext(e[0].id,!1),e)}renderPending(){return oo(this.turnContext(`pending`,!0),[])}connectedCallback(){super.connectedCallback(),this.api.meta().then(e=>this.meta=e,()=>this.meta=null)}get closed(){return this.meta?.me&&!this.meta.me.staff?this.t(`error.staff-only`):null}renderHeader(){return b`<header class="head" part="chat-head">
      <div class="title" role="heading" aria-level=${this.level}>${this.t(`chat.title`)}</div>
      ${this.newConversationButton()}
    </header>`}};W(`vetoable-chat`,so);var co=[`inbox`,`assistant`,`history`,`admin-agents`,`admin-activity`,`admin-review`,`admin-log`,`admin-settings`],lo=[`admin-agents`,`admin-activity`,`admin-review`,`admin-log`,`admin-settings`],uo={approvals:`inbox`,chat:`assistant`,log:`admin-log`,activity:`admin-activity`,agents:`admin-agents`},fo=[`waiting`,`mine`,`done`],po=`Approved,Applied,Rejected,Withdrawn,Stale,Expired,Failed`,mo=`Applied,Rejected,Withdrawn,Stale`;function ho(e,t){if(!e)return[`inbox`];let n=t=>e.features[t]!==!1;return co.filter(r=>{switch(r){case`inbox`:case`history`:return n(`changes`);case`assistant`:return e.features.chat===!0&&!t;case`admin-agents`:return e.features.agents===!0&&e.can.administer;case`admin-activity`:return e.features.agentRuns===!0&&e.can.viewAgentRuns;case`admin-review`:return e.features.reviewRecord===!0&&e.can.viewReviewRecord;case`admin-log`:return e.features.audit===!0&&e.can.readAudit;case`admin-settings`:return e.features.settings===!0&&e.can.viewSettings===!0}})}var go=new CSSStyleSheet;go.replaceSync(`:where(html) { color-scheme: inherit } :where(body) { margin: 0; font: 16px/1.5 system-ui, -apple-system, "Segoe UI", sans-serif }`);var _o=class extends U{static properties={heading:{},appPath:{attribute:`app-path`},readOnly:{attribute:`read-only`,type:Boolean,reflect:!0},page:{type:Boolean},meta:{state:!0},loaded:{state:!0},current:{state:!0},currentExt:{state:!0},extLoaded:{state:!0},tab:{state:!0},chosen:{state:!0},earlier:{state:!0}};static styles=[G,o`
      :host {
        min-height: 100%;
      }
      .console {
        background: var(--_page);
        color: var(--_ink);
        display: grid;
        grid-template-columns: 220px minmax(0, 1fr);
        grid-template-rows: auto 1fr;
        min-height: 100%;
      }
      .top {
        grid-column: 1 / -1;
        display: flex;
        flex-wrap: wrap;
        gap: 8px 16px;
        align-items: baseline;
        justify-content: space-between;
        padding: 16px 22px;
        border-bottom: 1px solid var(--_line);
      }
      .brand {
        margin: 0;
        font-size: var(--_lg);
        font-weight: 500;
        font-family: var(--_voice);
      }
      .tag {
        margin-left: 8px;
        padding: 2px 6px;
        border: 1px solid var(--_line);
        border-radius: var(--_radius-code);
        font-size: var(--_xs);
        font-weight: 600;
        color: var(--_muted);
        vertical-align: middle;
      }
      .who {
        display: flex;
        gap: 16px;
        align-items: baseline;
      }
      .me {
        font-size: var(--_sm);
        color: var(--_muted);
      }
      .me b {
        color: var(--_ink);
        font-weight: 600;
      }
      .admin {
        margin: 16px 0 4px;
        padding: 12px 12px 0;
        border-top: 1px solid var(--_line);
        font-size: var(--_xs);
        font-weight: 600;
        letter-spacing: 0.08em;
        text-transform: uppercase;
        color: var(--_muted);
      }
      .tabs {
        display: flex;
        flex-wrap: wrap;
        gap: 4px;
        margin: 0 0 16px;
        padding: 0;
        list-style: none;
        border-bottom: 1px solid var(--_line);
      }
      .tabs a {
        display: inline-flex;
        align-items: center;
        min-height: var(--_tap);
        padding: 0 12px;
        color: var(--_muted);
        text-decoration: none;
        font-weight: 500;
      }
      .tabs a[aria-current='page'] {
        color: var(--_ink);
        box-shadow: inset 0 -3px 0 var(--_accent);
        font-weight: 600;
      }
      .earlier {
        margin: 22px 0 0;
      }
      .earlier summary {
        cursor: pointer;
        color: var(--_muted);
        font-size: var(--_sm);
      }
      .back {
        color: var(--_accent);
        font-size: var(--_sm);
        font-weight: 600;
      }
      nav {
        padding: 16px 12px;
        border-right: 1px solid var(--_line);
      }
      nav ul {
        list-style: none;
        margin: 0;
        padding: 0;
        display: grid;
        gap: 4px;
      }
      nav a {
        display: flex;
        align-items: center;
        min-height: var(--_tap);
        padding: 0 12px;
        border-radius: var(--_radius);
        color: var(--_ink);
        text-decoration: none;
        font-weight: 500;
      }
      nav a:hover {
        background: var(--_soft);
      }
      nav a[aria-current='page'] {
        background: var(--_soft);
        box-shadow: inset 3px 0 0 var(--_accent);
        font-weight: 600;
      }
      main {
        min-width: 0;
        padding: 22px;
      }
      .say {
        margin: 0;
        padding: 22px;
        color: var(--_muted);
      }
      /* A phone, or a narrow host: the navigation becomes a row of tabs under the heading. */
      @container (max-width: 640px) {
        .console {
          grid-template-columns: minmax(0, 1fr);
          grid-template-rows: auto auto 1fr;
        }
        nav {
          padding: 8px 12px;
          border-right: 0;
          border-bottom: 1px solid var(--_line);
          overflow-x: auto;
          /* More items to the right (Admin): the strip fades at its edge, so it reads as one that scrolls. */
          mask-image: linear-gradient(to right, #000 calc(100% - 40px), transparent);
          scrollbar-width: thin;
        }
        nav[data-end] {
          mask-image: none;
        }
        nav ul {
          display: flex;
          gap: 4px;
        }
        nav a {
          white-space: nowrap;
        }
        .admin {
          margin: 0 0 0 8px;
          padding: 0 0 0 12px;
          border-top: 0;
          border-left: 1px solid var(--_line);
          align-self: center;
        }
        nav a[aria-current='page'] {
          box-shadow: inset 0 -3px 0 var(--_accent);
        }
        main {
          padding: 16px 12px;
        }
      }
    `];onHash=()=>this.readHash();constructor(){super(),this.heading=null,this.appPath=null,this.readOnly=!1,this.page=!1,this.meta=null,this.loaded=!1,this.current=null,this.currentExt=null,this.extLoaded={},this.tab=`waiting`,this.chosen=null,this.earlier=null}connectedCallback(){super.connectedCallback(),this.page&&!document.adoptedStyleSheets.includes(go)&&(document.adoptedStyleSheets=[go,...document.adoptedStyleSheets]),addEventListener(`hashchange`,this.onHash),this.readHash(),this.api.meta().catch(()=>null).then(e=>{this.meta=e,this.loaded=!0,e?.features.chat===!0&&this.api.listConversations(20).then(e=>this.earlier=e,()=>this.earlier=null)})}disconnectedCallback(){super.disconnectedCallback(),removeEventListener(`hashchange`,this.onHash)}readHash(){let[e=``,t=``]=location.hash.replace(/^#\/?/,``).split(`/`),n=e===`admin`?`admin-${t}`:uo[e]??e;this.currentExt=e===`ext`&&t?decodeURIComponent(t):null,this.current=this.currentExt===null&&co.includes(n)?n:null,this.tab=e===`inbox`&&fo.includes(t)?t:`waiting`,this.chosen=e===`inbox`&&t&&!fo.includes(t)?decodeURIComponent(t):null}get sections(){return ho(this.meta,this.readOnly)}extensions(){return this.meta?.extensions??[]}extension(e){let t=this.extLoaded[e.id];if(t===void 0&&queueMicrotask(()=>{this.extLoaded[e.id]===void 0&&(this.extLoaded={...this.extLoaded,[e.id]:`loading`},this.loadExtension(e))}),t===`failed`)return b`<p class="say" role="alert">${this.t(`console.ext.failed`)}</p>`;if(t!==`ok`)return b`<p class="say" role="status">${this.t(`loading`)}</p>`;let n=document.createElement(e.element);return this.readOnly&&n.setAttribute(`read-only`,``),this.baseUrl&&n.setAttribute(`base-url`,this.baseUrl),n}async loadExtension(e){this.extLoaded={...this.extLoaded,[e.id]:await $r(e)?`ok`:`failed`}}inbox(){let e=this.t.bind(this),t=this.tab===`mine`?b`<vetoable-changes view="mine" detail="inline" heading-level="2"></vetoable-changes>`:this.tab===`done`?b`<vetoable-changes view="all" status=${po} detail="inline" heading-level="2"></vetoable-changes>`:b`<vetoable-inbox heading-level="2" .selected=${this.chosen} @vetoable-open-mine=${()=>location.hash=`#/inbox/mine`}></vetoable-inbox>`;return b`<ul class="tabs" part="tabs" aria-label=${e(`console.section.inbox`)}>
        ${fo.map(t=>b`<li><a href=${t===`waiting`?`#/inbox`:`#/inbox/${t}`} aria-current=${t===this.tab?`page`:C}>${e(`console.inbox.${t}`)}</a></li>`)}
      </ul>
      ${t}`}section(e){switch(e){case`inbox`:return this.inbox();case`assistant`:return b`<vetoable-chat heading-level="2"></vetoable-chat>
          ${this.earlier&&this.earlier.length>1?b`<details class="earlier" part="earlier"><summary>${this.t(`console.assistant.earlier`)}</summary>
                <ul class="conversations">
                  ${this.earlier.slice(1).map(e=>b`<li><button type="button" class="linkish" part="conversation" @click=${()=>this.continueWith(e.id)}>${e.title??this.t(`console.assistant.untitled`)}</button>
                      ${e.createdAt?b`<span class="me">${new Date(e.createdAt).toLocaleDateString()}</span>`:C}</li>`)}
                </ul></details>`:this.earlier===null&&this.meta?.features.agentRuns===!0?b`<details class="earlier"><summary>${this.t(`console.assistant.earlier`)}</summary><vetoable-agent-runs mine heading-level="2"></vetoable-agent-runs></details>`:C}`;case`history`:return b`<vetoable-changes view="all" status=${mo} detail="inline" heading-level="2"></vetoable-changes>`;case`admin-agents`:return b`<vetoable-agents heading-level="2"></vetoable-agents>`;case`admin-activity`:return b`<vetoable-agent-runs heading-level="2"></vetoable-agent-runs>`;case`admin-review`:return b`<vetoable-review-record heading-level="2"></vetoable-review-record>`;case`admin-log`:return b`<vetoable-audit heading-level="2"></vetoable-audit>`;case`admin-settings`:return b`<vetoable-settings heading-level="2"></vetoable-settings>`}}continueWith(e){let t=this.renderRoot.querySelector(`vetoable-chat`);t&&(t.conversationId=e,t.loadHistory(e))}scrolled(e){e.toggleAttribute(`data-end`,e.scrollLeft+e.clientWidth>=e.scrollWidth-2)}go(e,t){e.button!==0||e.metaKey||e.ctrlKey||e.shiftKey||e.altKey||(this.current=t,this.tab=`waiting`,this.chosen=null)}href(e){return e.startsWith(`admin-`)?`#/admin/${e.slice(6)}`:`#/${e}`}render(){let e=this.t.bind(this),t=this.sections,n=this.extensions(),r=this.currentExt?n.find(e=>e.id===this.currentExt)??null:null,i=r?null:this.current&&t.includes(this.current)?this.current:t[0]??null,a=this.meta?.me,o=this.loaded?this.meta&&!a?b`<p class="say" role="status">${e(`console.signed-out`)}</p>`:a&&!a.staff?b`<p class="say" role="status">${e(`error.staff-only`)}</p>`:r?b`<vetoable-root base-url=${this.baseUrl??C} ?read-only=${this.readOnly}>${this.extension(r)}</vetoable-root>`:i?b`<vetoable-root base-url=${this.baseUrl??C} ?read-only=${this.readOnly}>${this.section(i)}</vetoable-root>`:b`<p class="say" role="status">${e(`console.nothing`)}</p>`:b`<p class="say" role="status">${e(`loading`)}</p>`;return b`<div class="console" part="console">
      <header class="top">
        <h1 class="brand" part="heading"><slot name="heading">${this.heading||e(`console.title`)}</slot>${this.readOnly?b`<span class="tag">${e(`console.read-only`)}</span>`:C}</h1>
        <div class="who">
          ${a?.name?b`<span class="me" part="me">${e(`console.signed-in`)} <b>${a.name}</b></span>`:C}
          ${this.appPath?b`<a class="back" part="back" href=${this.appPath}>← ${e(`console.back`)}</a>`:C}
        </div>
      </header>
      <nav part="nav" aria-label=${e(`console.nav`)} @scroll=${e=>this.scrolled(e.currentTarget)}>
        <ul>
          ${[...t.filter(e=>!lo.includes(e)).map(e=>({s:e,x:null})),...n.filter(e=>e.group!==`admin`).map(e=>({s:null,x:e})),...t.filter(e=>lo.includes(e)).map(e=>({s:e,x:null})),...n.filter(e=>e.group===`admin`).map(e=>({s:null,x:e}))].map((t,n,a)=>{let o=t.s?lo.includes(t.s):t.x.group===`admin`,s=a[n-1],c=s?s.s?lo.includes(s.s):s.x.group===`admin`:!1;return b`${o&&!c?b`<li class="admin" part="admin">${e(`console.admin`)}</li>`:C}
              ${t.s?b`<li><a href=${this.href(t.s)} aria-current=${t.s===i?`page`:C} @click=${e=>this.go(e,t.s)}>${e(`console.section.${t.s}`)}</a></li>`:b`<li><a href=${`#/ext/${encodeURIComponent(t.x.id)}`} aria-current=${t.x===r?`page`:C} @click=${()=>{this.currentExt=t.x.id}}>${t.x.title}</a></li>`}`})}
        </ul>
      </nav>
      <main part="main" id="main" aria-label=${r?r.title:e(i?`console.section.${i}`:`console.title`)}>${o}</main>
    </div>`}};W(`vetoable-console`,_o);var vo=5,yo=9,bo=[`Approved`,`Applied`,`Rejected`,`Stale`,`Expired`,`Failed`],xo=class e extends U{static properties={href:{},meta:{state:!0},items:{state:!0},news:{state:!0},open:{state:!0}};static styles=[G,o`
      :host {
        display: inline-block;
        position: relative;
        container-type: normal;
      }
      :host([hidden]) {
        display: none;
      }
      .bell {
        position: relative;
        display: inline-grid;
        place-items: center;
        width: var(--_tap);
        height: var(--_tap);
        border: 0;
        border-radius: 50%;
        background: transparent;
        color: var(--_ink);
        cursor: pointer;
      }
      .bell:hover {
        background: var(--_soft);
      }
      .bell svg {
        width: 22px;
        height: 22px;
      }
      .count {
        position: absolute;
        top: 4px;
        right: 2px;
        min-width: 18px;
        height: 18px;
        padding: 0 5px;
        border-radius: var(--_radius-chip);
        background: var(--_accent);
        color: var(--_on-accent);
        font-size: var(--_xs);
        font-weight: 700;
        line-height: 18px;
        text-align: center;
      }
      .pop {
        position: absolute;
        right: 0;
        top: calc(100% + 4px);
        z-index: 10;
        width: min(340px, 92vw);
        padding: 8px;
        border: 1px solid var(--_line);
        border-radius: var(--_radius);
        background: var(--_bg);
        color: var(--_ink);
        box-shadow: var(--_shadow);
      }
      .pop h2 {
        margin: 4px 8px 8px;
        font-size: var(--_sm);
        font-weight: 600;
      }
      ul {
        list-style: none;
        margin: 0;
        padding: 0;
      }
      .row {
        display: flex;
        gap: 8px;
        align-items: baseline;
        width: 100%;
        min-height: var(--_tap);
        padding: 8px;
        border: 0;
        border-radius: var(--_radius-code);
        background: transparent;
        color: inherit;
        text-align: left;
        cursor: pointer;
      }
      .row:hover {
        background: var(--_soft);
      }
      .row .t {
        flex: 1;
        min-width: 0;
        overflow-wrap: break-word;
      }
      .none {
        margin: 8px;
        color: var(--_muted);
        font-size: var(--_sm);
      }
      .dot {
        flex: none;
        width: 8px;
        height: 8px;
        border-radius: 50%;
        background: var(--_accent);
        align-self: center;
      }
      .dot.read {
        background: transparent;
      }
      .all {
        display: block;
        margin: 4px 8px;
        padding: 8px 0 4px;
        border-top: 1px solid var(--_line);
        color: var(--_accent);
        font-weight: 600;
        font-size: var(--_sm);
      }
    `];seen=/* @__PURE__ */ new Set;offLists=null;outside=e=>{this.open&&!e.composedPath().includes(this)&&this.close(!1)};constructor(){super(),this.href=`/vetoable`,this.meta=void 0,this.items=[],this.news=[],this.open=!1}connectedCallback(){super.connectedCallback(),this.start(),document.addEventListener(`pointerdown`,this.outside)}disconnectedCallback(){super.disconnectedCallback(),this.offLists?.(),this.offLists=null,document.removeEventListener(`pointerdown`,this.outside)}async start(){this.meta=await this.api.meta().catch(()=>`error`),this.shown&&(await this.refresh(),this.offLists??=this.api.onListsChanged(()=>void this.refresh()))}get shown(){let e=this.meta;return e===void 0||e===`error`?!1:e===null||!!e.me?.staff&&e.features.changes!==!1}async refresh(){this.seen=this.readSeen();try{this.items=(await this.api.listChangeSets({view:`waiting-for-me`,limit:10})).items}catch{}try{this.news=(await this.api.listChangeSets({view:`mine`,status:[...bo],limit:vo})).items}catch{}}get seenKey(){let e=this.meta&&this.meta!==`error`?this.meta.me?.id??``:``;return`vetoable-bell-seen:${this.api.baseUrl}:${e}`}readSeen(){try{return new Set(JSON.parse(localStorage.getItem(this.seenKey)??`[]`))}catch{return/* @__PURE__ */ new Set}}static mark(e){return`${e.id}:${e.version}`}get unread(){return this.news.filter(t=>!this.seen.has(e.mark(t)))}markRead(){if(this.unread.length===0)return;let t=[...this.news.map(e.mark),...this.seen].slice(0,50);try{localStorage.setItem(this.seenKey,JSON.stringify(t))}catch{}}newsLine(e){let t=this.t.bind(this),n=(e.actionLabel??J(this.words,e,V)).toLowerCase(),r=[...e.decisions].reverse()[0],i=r?.by??``;switch(e.status){case`rejected`:return r?.reason?t(`bell.mine.rejected.why`,{by:i,what:n,reason:r.reason}):t(`bell.mine.rejected`,{by:i,what:n});case`applied`:return t(`bell.mine.applied`,{by:i,what:n});case`approved`:return t(`bell.mine.approved`,{by:i,what:n});case`stale`:return t(`bell.mine.stale`,{what:n});case`expired`:return t(`bell.mine.expired`,{what:n});default:return t(`bell.mine.failed`,{what:n})}}toggle(){this.open?this.close(!0):this.show()}show(){this.open=!0,this.markRead(),this.updateComplete.then(()=>this.renderRoot.querySelector(`.pop .row, .pop .all`)?.focus())}close(e){this.open=!1,e&&this.updateComplete.then(()=>this.renderRoot.querySelector(`.bell`)?.focus())}key(e){e.key===`Escape`&&this.open&&(e.preventDefault(),this.close(!0))}updated(){this.toggleAttribute(`hidden`,!this.shown)}render(){if(!this.shown)return C;let t=this.t.bind(this),n=this.items.length,r=this.unread,i=n+r.length;return b`<span @keydown=${e=>this.key(e)}>
      <button type="button" class="bell" part="bell" aria-label=${[n===0?null:t(n===1?`list.count.waiting-for-me.one`:`list.count.waiting-for-me.many`,{n:n>yo?`${yo}+`:n}),r.length===0?null:t(r.length===1?`bell.mine.new.one`:`bell.mine.new.many`,{n:r.length})].filter(Boolean).join(`; `)||t(`bell.none`)} aria-expanded=${this.open?`true`:`false`} aria-haspopup="dialog" @click=${()=>this.toggle()}>
        <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
          <path d="M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15z" />
          <path d="M10 20a2 2 0 0 0 4 0" />
        </svg>
        ${i>0?b`<span class="count" part="count" aria-hidden="true">${i>yo?`${yo}+`:i}</span>`:C}
      </button>
      ${this.open?b`<div class="pop" part="popover" role="dialog" aria-label=${t(`bell.title`)}>
            <h2>${t(`bell.title`)}</h2>
            ${n===0?b`<p class="none">${t(`bell.none`)}</p>`:b`<ul>
                  ${this.items.slice(0,vo).map(e=>b`<li>
                      <button type="button" class="row" part="bell-item" @click=${()=>this.choose(e.id)}>
                        <span class="t">${J(this.words,e,V)}</span>${Y(e.createdAt,!0)}
                      </button>
                    </li>`)}
                </ul>`}
            ${this.news.length>0?b`<h2>${t(`bell.mine.title`)}</h2>
                  <ul>
                    ${this.news.map(t=>b`<li>
                        <button type="button" class="row" part="bell-news" data-read=${this.seen.has(e.mark(t))?`yes`:`no`} @click=${()=>this.choose(t.id)}>
                          <span class=${this.seen.has(e.mark(t))?`dot read`:`dot`} aria-hidden="true"></span>
                          <span class="t">${this.newsLine(t)}</span>
                        </button>
                      </li>`)}
                  </ul>`:C}
            <a class="all" part="all" href=${this.href}>${t(`bell.all`)} →</a>
          </div>`:C}
    </span>`}choose(e){this.close(!1),this.openChange({changeId:e})}};W(`vetoable-bell`,xo);var So=class extends U{static properties={consolePath:{attribute:`console-path`},meta:{state:!0},open:{state:!0},unread:{state:!0},closing:{state:!0}};static styles=[G,o`
      :host {
        display: contents;
      }
      .launch {
        position: fixed;
        right: var(--vt-assistant-inset, 20px);
        bottom: var(--vt-assistant-inset, 20px);
        z-index: var(--vt-layer, 1000);
        display: grid;
        place-items: center;
        width: 52px;
        height: 52px;
        border: 1px solid var(--_line);
        border-radius: 50%;
        background: var(--_bg);
        box-shadow: var(--_shadow);
        color: var(--_ai);
        font-size: var(--_lg);
        line-height: 1;
        cursor: pointer;
        transition: transform 0.18s cubic-bezier(0.2, 0.7, 0.2, 1);
      }
      .launch:hover {
        transform: translateY(-1px);
      }
      .launch:focus-visible,
      .panel :focus-visible {
        outline: 2px solid var(--_accent);
        outline-offset: 2px;
      }
      .dot {
        position: absolute;
        top: 6px;
        right: 6px;
        width: 9px;
        height: 9px;
        border-radius: 50%;
        background: var(--_ai);
        box-shadow: 0 0 0 2px var(--_bg);
      }
      .panel {
        position: fixed;
        /* The host's own header (its bell, its account) stays visible and clickable above the panel (rehearsal 2). */
        top: var(--vt-assistant-top, 64px);
        right: 0;
        bottom: 0;
        z-index: var(--vt-layer, 1000);
        display: flex;
        flex-direction: column;
        width: min(var(--vt-assistant-width, 400px), 100vw);
        background: var(--_bg);
        color: var(--_ink);
        border-left: 1px solid var(--_line);
        border-radius: 16px 0 0 16px;
        border-top: 1px solid var(--_line);
        overscroll-behavior: contain;
        box-shadow:
          -1px 0 0 var(--_line),
          -14px 0 36px -12px light-dark(rgb(16 18 22 / 0.18), rgb(0 0 0 / 0.6));
        container-type: inline-size;
        transition:
          transform 0.18s cubic-bezier(0.2, 0.7, 0.2, 1),
          opacity 0.18s;
      }
      .panel[hidden] {
        display: none;
      }
      /* Opening and closing: 24 px and a fade, 180 ms (polish 3); none with reduced motion. Opening is a CSS animation of
         a panel that is already open - it never waits for a frame of script, so a click on a busy page opens it at once. */
      .panel[data-state='open'] {
        animation: vt-enter 0.18s cubic-bezier(0.2, 0.7, 0.2, 1);
      }
      @keyframes vt-enter {
        from {
          transform: translateX(24px);
          opacity: 0;
        }
      }
      .panel[data-state='closed'] {
        transform: translateX(24px);
        opacity: 0;
        pointer-events: none;
      }
      @media (prefers-reduced-motion: reduce) {
        .panel,
        .launch {
          transition: none;
        }
        .panel[data-state='open'] {
          animation: none;
        }
        .panel[data-state='closed'] {
          transform: none;
        }
      }
      .top {
        display: flex;
        gap: 12px;
        align-items: center;
        padding: 12px 12px 12px 20px;
        border-bottom: 1px solid var(--_line);
      }
      .title {
        flex: 1;
        margin: 0;
        font-size: var(--_md);
        font-weight: 600;
      }
      /* The header's three actions: quiet text buttons, sans 0.9, the soft surface on hover (polish 4). */
      .ghost {
        display: inline-flex;
        gap: 6px;
        align-items: center;
        min-height: 32px;
        padding: 6px 8px;
        border: 0;
        border-radius: 8px;
        background: transparent;
        color: var(--_muted);
        font: inherit;
        font-size: var(--_sm);
        text-decoration: none;
        white-space: nowrap;
        cursor: pointer;
      }
      .ghost:hover {
        background: var(--_soft);
        color: var(--_ink);
      }
      .close {
        min-width: 32px;
        justify-content: center;
      }
      .close .word {
        display: none;
      }
      vetoable-chat {
        display: block;
        flex: 1;
        min-height: 0;
        --vt-chat-height: 100%;
      }
      /* The panel's own header names it: the chat's would say "Assistant" a second time. */
      vetoable-chat::part(chat-head) {
        display: none;
      }
      vetoable-chat::part(chat) {
        height: 100%;
        border: 0;
        border-radius: 0;
        box-shadow: none;
      }
      .trap {
        position: absolute;
        width: 1px;
        height: 1px;
        overflow: hidden;
      }
      /* A phone: the whole screen, a Close with its word at the top. */
      @media (max-width: 520px) {
        .panel {
          top: 0;
          width: 100vw;
          border-radius: 0;
          border-left: 0;
          border-top: 0;
        }
        .close .word {
          display: inline;
        }

      }
    `];last=null;watching=/* @__PURE__ */ new Map;constructor(){super(),this.consolePath=`/vetoable`,this.meta=void 0,this.open=!1,this.unread=!1,this.closing=!1}connectedCallback(){super.connectedCallback(),document.addEventListener(`click`,this.coveredClick,!0),this.api.meta().catch(()=>`error`).then(e=>{this.meta=e,this.unread=this.readSeen().unread===!0})}disconnectedCallback(){super.disconnectedCallback(),document.removeEventListener(`click`,this.coveredClick,!0);for(let e of this.watching.values())e();this.watching.clear()}coveredClick=e=>{if(!e.isTrusted||e.button!==0)return;let t=e.composedPath()[0];if(t!==document.documentElement&&t!==document.body)return;let n=this.renderRoot?.querySelector(`.launch`);if(!n)return;let r=n.getBoundingClientRect();e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom||(e.preventDefault(),this.open?this.hide():this.show())};get shown(){let e=this.meta;return!e||e===`error`?!1:!!e.me?.staff&&e.features.chat===!0}get seenKey(){let e=this.meta&&this.meta!==`error`?this.meta.me?.id??``:``;return`vetoable-assistant-seen:${this.api.baseUrl}:${e}`}readSeen(){try{return JSON.parse(localStorage.getItem(this.seenKey)??`{}`)}catch{return{}}}writeSeen(e){try{localStorage.setItem(this.seenKey,JSON.stringify({...this.readSeen(),...e}))}catch{}}mark(){this.open||(this.unread=!0,this.writeSeen({unread:!0}))}onUpdate(e){let t=this.readSeen(),n=t.conversationId===e.conversationId?t.answers??0:null;this.open?this.writeSeen({conversationId:e.conversationId,answers:e.answers}):n!==null&&e.answers>n?this.mark():n===null&&this.writeSeen({conversationId:e.conversationId,answers:e.answers}),this.last=e;for(let t of e.changeIds)this.watching.has(t)||this.watching.set(t,this.api.watch(t,e=>this.onChange(t,e)))}onChange(e,t){if(!t)return;let n=this.readSeen().versions??{},r=n[e];this.writeSeen({versions:{...n,[e]:t.version}}),r!==void 0&&t.version>r&&this.mark()}get chat(){return this.renderRoot.querySelector(`vetoable-chat`)}show(){this.unread=!1,this.writeSeen({unread:!1,...this.last?{conversationId:this.last.conversationId,answers:this.last.answers}:{}}),this.closing=!1,this.open=!0,this.updateComplete.then(()=>this.focusFirst())}hide(){let e=!matchMedia(`(prefers-reduced-motion: reduce)`).matches;this.closing=e,e&&setTimeout(()=>this.closing=!1,180),this.open=!1,this.updateComplete.then(()=>this.renderRoot.querySelector(`.launch`)?.focus({preventScroll:!0}))}focusFirst(){let e=this.chat?.shadowRoot?.querySelector(`textarea`);e?e.focus({preventScroll:!0}):customElements.whenDefined(`vetoable-chat`).then(()=>this.chat?.updateComplete.then(()=>this.open&&this.chat?.shadowRoot?.querySelector(`textarea`)?.focus({preventScroll:!0})))}focusLast(){let e=this.chat?.shadowRoot;(e?.querySelector(`.send:not([disabled])`)??e?.querySelector(`textarea`)??this.renderRoot.querySelector(`.close`))?.focus({preventScroll:!0})}key(e){e.key===`Escape`&&(e.preventDefault(),this.hide())}render(){if(!this.shown)return C;let e=this.t.bind(this),t=this.consolePath.replace(/\/+$/,``);return b`<button
        type="button"
        class="launch"
        part="launcher"
        aria-label=${this.unread?e(`assistant.label.new`):e(`assistant.label`)}
        aria-expanded=${this.open?`true`:`false`}
        aria-controls="panel"
        @click=${()=>this.open?this.hide():this.show()}
      >
        <span aria-hidden="true">✦</span>${this.unread?b`<span class="dot" part="dot" aria-hidden="true"></span>`:C}
      </button>
      <section id="panel" class="panel" part="panel" role="dialog" aria-label=${e(`assistant.title`)} data-state=${this.open?`open`:`closed`} ?hidden=${!this.open&&!this.closing} @keydown=${e=>this.key(e)}>
        <span class="trap" tabindex="0" @focus=${()=>this.focusLast()}></span>
        <header class="top">
          <h2 class="title">${e(`assistant.title`)}</h2>
          <button type="button" class="ghost new" part="new-conversation" aria-label=${e(`chat.new`)} title=${e(`chat.new`)} @click=${()=>this.chat?.newConversation()}>
            <span aria-hidden="true">＋ ${e(`chat.new.short`)}</span>
          </button>
          <a class="ghost to-console" part="to-console" href=${`${t}#/assistant`}>${e(`assistant.console`)} ↗</a>
          <button type="button" class="ghost close" part="close" aria-label=${e(`assistant.close`)} @click=${()=>this.hide()}>
            <span aria-hidden="true">✕</span><span class="word"> ${e(`assistant.close`)}</span>
          </button>
        </header>
        <vetoable-chat heading-level="3" console-path=${t} base-url=${this.baseUrl??C} theme=${this.theme??C} @vetoable-chat-update=${e=>this.onUpdate(e.detail)}></vetoable-chat>
        <span class="trap" tabindex="0" @focus=${()=>this.renderRoot.querySelector(`.to-console`)?.focus({preventScroll:!0})}></span>
      </section>`}};W(`vetoable-assistant`,So),W(`vetoable-root`,Zn);export{Gi as VetoableAgentRun,Ea as VetoableAgentRuns,Ma as VetoableAgents,So as VetoableAssistant,wa as VetoableAudit,xo as VetoableBell,fa as VetoableChange,Bi as VetoableChangeDialog,_a as VetoableChanges,so as VetoableChat,yn as VetoableClient,_o as VetoableConsole,U as VetoableElement,va as VetoableInbox,ya as VetoableRecordBadge,Pi as VetoableRecordHistory,Ia as VetoableReviewRecord,Zn as VetoableRoot,Ha as VetoableSettings,Sn as configure,Un as messagesEn,wn as recordKey,Gn as setMessages};
