import { ModelDto } from '@/types/adminApis';

import {
  ModelAction,
  ModelActionTypes,
} from '@/reducers/model.reducer';

export const setModels = (models: ModelDto[]): ModelAction => ({
  type: ModelActionTypes.SET_MODELS,
  payload: models,
});

export const setModelMap = (models: ModelDto[]): ModelAction => {
  const modelMap: Record<string, ModelDto> = {};
  models.forEach((x) => {
    modelMap[x.modelId] = x;
  });
  return {
    type: ModelActionTypes.SET_MODEL_MAP,
    payload: modelMap,
  };
};

