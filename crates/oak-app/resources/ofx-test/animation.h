/* Independent scalar, position and colour tracks. Emit six bits per
 * channel so a decoded delivery frame can be compared without a LUT. */
static OfxStatus animationEntry(const char *action, const void *handle,
                                 OfxPropertySetHandle in, OfxPropertySetHandle out)
{
    OfxPropertySetHandle props = NULL;
    if (!strcmp(action,kOfxActionDescribe) || !strcmp(action,kOfxImageEffectActionDescribeInContext)) {
        OfxStatus st = describeFilter(handle,0,0);
        if (st) return st;
        const char *types[] = {kOfxParamTypeDouble2D,kOfxParamTypeRGBA,kOfxParamTypePushButton};
        const char *names[] = {"position","tint","configure"};
        for (int i=0;i<3;i++) {
            st=g_paramSuite->paramDefine((OfxParamSetHandle)handle,types[i],names[i],&props);
            if (st) return st;
            propSetString(props,kOfxPropLabel,0,names[i]);
        }
        return kOfxStatOK;
    }
    if (!strcmp(action,kOfxActionInstanceChanged)) {
        char *key = NULL;
        g_propSuite->propGetString(in,kOfxPropName,0,&key);
        if (key && !strcmp(key,"configure")) {
            if (g_paramSuite->paramGetPropertySet(animation_param(handle,"gain"),&props)) return kOfxStatFailed;
            propSetString(props,kOfxPropLabel,0,"Dynamic gain");
            propSetString(props,kOfxParamPropHint,0,"New limits");
            g_propSuite->propSetDouble(props,kOfxParamPropMin,0,-4.);
            g_propSuite->propSetDouble(props,kOfxParamPropMax,0,4.);
            if (g_paramSuite->paramGetPropertySet(animation_param(handle,"debug"),&props)) return kOfxStatFailed;
            g_propSuite->propSetInt(props,kOfxParamPropSecret,0,0);
            g_propSuite->propSetInt(props,kOfxParamPropEnabled,0,0);
            if (g_paramSuite->paramGetPropertySet(animation_param(handle,"mode"),&props)) return kOfxStatFailed;
            const char *choices[]={"One","Two","Three"};
            return propSetStringN(props,kOfxParamPropChoiceOption,3,choices);
        }
    }
    if (strcmp(action,kOfxImageEffectActionRender)) return mainEntry(action,handle,in,out);
    double t,gain,x,y,r,g,b,a;
    if (propGetDouble(in,kOfxPropTime,0,&t) ||
        g_paramSuite->paramGetValueAtTime(animation_param(handle,"gain"),t,&gain) ||
        g_paramSuite->paramGetValueAtTime(animation_param(handle,"position"),t,&x,&y) ||
        g_paramSuite->paramGetValueAtTime(animation_param(handle,"tint"),t,&r,&g,&b,&a))
        return kOfxStatFailed;
    OperationImage dst={0};
    if (operationImage(handle,"Output",t,&dst)) return kOfxStatFailed;
    int codes[]={(int)round(gain*32),(int)round(y*32),(int)round(b*32)};
    for (int j=0;j<dst.bounds[3];j++) for(int i=0;i<dst.bounds[2];i++){
        int bit=18*i/dst.bounds[2];
        float *p=operationPixel(&dst,i,j);
        p[0]=p[1]=p[2]=(float)((codes[bit/6]>>(bit%6))&1);
        p[3]=1.f;
    }
    return g_imageEffectSuite->clipReleaseImage(dst.image);
}
static const OfxPlugin animationPlugin={kOfxImageEffectPluginApi,1,"org.oak.test-plugin.animation",1,0,setHost,animationEntry};
